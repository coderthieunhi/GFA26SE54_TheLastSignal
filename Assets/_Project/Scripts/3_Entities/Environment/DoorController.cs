using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Player;
using TheLastSignal.UI;

namespace TheLastSignal.Entities.Environment
{
    public enum DoorState
    {
        Closed,
        Open
    }

    /// <summary>
    /// Manages state for interactive facility doors. Implements unified IInteractable interface.
    /// Toggles BoxCollider2D blocker and updates visual state when interacted with ([E]).
    /// Maintains static registry for network synchronization.
    ///
    /// Story 3.5: Door Open/Closed is Host-authoritative, replicated via its OWN per-door
    /// NetworkVariable&lt;DoorState&gt; (one door, one NetworkObject, one NetworkVariable — 12 doors can't
    /// share a singleton). A client interacting sends RequestToggleRpc; the Host validates (requester
    /// actually in range) and writes networkState; every peer (Host included) reacts only via
    /// networkState's OnValueChanged callback, never by mutating state directly
    /// (ARCHITECTURE_RULES.md Rule 2/3). In single-player (no NetworkManager, IsSpawned always false)
    /// Interact() falls back to mutating locally, exactly as before this story.
    /// </summary>
    [RequireComponent(typeof(BoxCollider2D))]
    [RequireComponent(typeof(NetworkObject))]
    public class DoorController : NetworkBehaviour, IInteractable
    {
        private static readonly Dictionary<string, DoorController> doorRegistry = new Dictionary<string, DoorController>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetDoorRegistry()
        {
            doorRegistry.Clear();
            lastGlobalDoorAudioTime = -10f;
        }

        public static DoorController GetDoor(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            doorRegistry.TryGetValue(name, out var door);
            return door;
        }

        public static IReadOnlyDictionary<string, DoorController> AllDoors => doorRegistry;

        [Header("State")]
        [Tooltip("Starting state, applied to the NetworkVariable by the Host on spawn.")]
        [SerializeField] private DoorState initialState = DoorState.Closed;
        [SerializeField] private string doorName = "Door";
        [SerializeField] private bool blockMonsterInteraction = false;
        [SerializeField] private bool controlledByNodeBOnly = false;

        [Header("Components")]
        [SerializeField] private BoxCollider2D physicalCollider;
        [SerializeField] private SpriteRenderer spriteRenderer;
        [SerializeField] private ShadowCaster2D shadowCaster;

        [Header("Door Sprites")]
        [SerializeField] private Sprite closedSprite;
        [SerializeField] private Sprite openSprite;

        [Header("Visual Feedback (Color Fallback)")]
        [SerializeField] private Color closedColor = new Color(0.95f, 0.45f, 0.15f, 1f); // Warning orange/red
        [SerializeField] private Color openColor = new Color(0.2f, 0.8f, 0.4f, 0.35f);    // Translucent green

        /// <summary>Host-write, everyone-read. The single source of truth for this door's state.</summary>
        private readonly NetworkVariable<DoorState> networkState = new NetworkVariable<DoorState>(
            DoorState.Closed, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Non-networked fallback used only when there is no NetworkManager at all (single-player).</summary>
        private DoorState localState = DoorState.Closed;

        private AudioSource audioSource;
        private bool hasInitializedVisualState = false;
        private readonly TheLastSignal.Core.Bootstrap.ServerRpcRateLimiter toggleRateLimiter =
            new TheLastSignal.Core.Bootstrap.ServerRpcRateLimiter(0.25f);

        // Shade Node B prying & temporary auto-reclose runtime state
        private PlayerController shadeBreachChanneler;
        private float shadeBreachProgress;
        private float shadeBreachDuration = 1.8f;
        private float nextBreachNoiseTime;
        private Coroutine temporaryAutoCloseCoroutine;
        private GameObject breachProgressRoot;
        private Image breachFillImage;
        private TextMeshProUGUI breachLabel;

        private static Sprite sharedVaporSprite;
        private static AudioClip sharedOpenClip;
        private static AudioClip sharedCloseClip;
        private static float lastGlobalDoorAudioTime = -10f;

        public event System.Action<DoorState> OnStateChanged;

        public DoorState CurrentState => IsSpawned ? networkState.Value : localState;
        public bool IsOpen => CurrentState == DoorState.Open;
        public string DoorName
        {
            get => doorName;
            set => doorName = value;
        }
        public string DisplayName => DisplayDoorName;

        private string DisplayDoorName => string.IsNullOrEmpty(doorName)
            ? TheLastSignal.Core.GameLocalization.Text("Khu Vực", "Sector")
            : TheLastSignal.Core.GameLocalization.LocalizeStationName(doorName);

        public string InteractionPrompt
        {
            get
            {
                if (IsNodeBControlledDoor && IsShadeAllowedNodeBBreach(PlayerController.Local))
                {
                    float sec = GetShadeBreachDuration();
                    return TheLastSignal.Core.GameLocalization.Text(
                        $"[E] Giữ {sec:0.0}s: Cạy Cửa {DisplayDoorName} (Gây tiếng động)",
                        $"[E] Hold {sec:0.0}s: Pry Open {DisplayDoorName} (Noise)");
                }
                return CurrentState == DoorState.Open
                    ? TheLastSignal.Core.GameLocalization.Text($"[E] Đóng Cửa {DisplayDoorName} (Gây tiếng động)", $"[E] Close {DisplayDoorName} Door (Noise)")
                    : TheLastSignal.Core.GameLocalization.Text($"[E] Mở Cửa {DisplayDoorName} (Gây tiếng động)", $"[E] Open {DisplayDoorName} Door (Noise)");
            }
        }
        public string GetInteractionPrompt() => InteractionPrompt;

        public bool IsNodeBControlledDoor =>
            controlledByNodeBOnly ||
            doorName == "Door_CargoHold_North" ||
            doorName == "Door_MessHall" ||
            doorName == "Door_VentShaft";

        public bool IsAirlockDoor =>
            !string.IsNullOrEmpty(doorName) &&
            doorName.IndexOf("Airlock", System.StringComparison.OrdinalIgnoreCase) >= 0;

        public bool IsDroneTemporaryOpenDoor => IsNodeBControlledDoor || IsAirlockDoor;

        public bool HasTemporaryOpenActive => temporaryAutoCloseCoroutine != null;

        public bool BlocksMonsterInteraction =>
            blockMonsterInteraction ||
            (!string.IsNullOrEmpty(doorName) &&
             (doorName.IndexOf("Airlock", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
              doorName.IndexOf("Bedroom", System.StringComparison.OrdinalIgnoreCase) >= 0));

        private float GetShadeBreachDuration()
        {
            NodeBJunctionTerminal hub = NodeBJunctionTerminal.ActiveInstance;
            return (hub != null && hub.IsBlackout) ? 1.5f : 1.8f;
        }

        /// <summary>
        /// Option 1: The Shade can pry open closed Node B doors (Cargo Hold, Mess Hall, Vent Shaft) with
        /// a short delay + loud warning noise so survivors cannot trap Shade out, while Airlock/Bedroom remain blocked.
        /// </summary>
        private bool IsShadeAllowedNodeBBreach(PlayerController player)
        {
            return player != null &&
                   player.IsMonster &&
                   !BlocksMonsterInteraction &&
                   IsNodeBControlledDoor &&
                   CurrentState == DoorState.Closed;
        }

        public bool CanInteract(PlayerController player)
        {
            if (IsNodeBControlledDoor)
            {
                return IsShadeAllowedNodeBBreach(player);
            }

            if (player != null && player.IsMonster && BlocksMonsterInteraction)
            {
                return false;
            }
            return true;
        }

        private void Awake()
        {
            if (physicalCollider == null)
            {
                physicalCollider = GetComponent<BoxCollider2D>();
            }

            if (spriteRenderer == null)
            {
                spriteRenderer = GetComponent<SpriteRenderer>();
            }

            if (shadowCaster == null)
            {
                shadowCaster = GetComponent<ShadowCaster2D>();
            }

            EnsureAudioSetup();

            localState = initialState;
            RegisterDoor();
            ApplyState(playFeedback: false);
            hasInitializedVisualState = true;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            if (IsServer)
            {
                networkState.Value = initialState;
            }

            networkState.OnValueChanged += HandleNetworkStateChanged;

            // Late-join safety net + immediate visual sync to whatever the Host has already replicated.
            ApplyState(playFeedback: false);
            hasInitializedVisualState = true;
        }

        public override void OnNetworkDespawn()
        {
            networkState.OnValueChanged -= HandleNetworkStateChanged;
            CancelShadeBreachChannel();
            if (temporaryAutoCloseCoroutine != null)
            {
                StopCoroutine(temporaryAutoCloseCoroutine);
                temporaryAutoCloseCoroutine = null;
            }
            base.OnNetworkDespawn();
        }

        public override void OnDestroy()
        {
            UnregisterDoor();
            base.OnDestroy();
        }

        private void RegisterDoor()
        {
            string key = string.IsNullOrEmpty(doorName) ? gameObject.name : doorName;
            doorRegistry[key] = this;
        }

        private void UnregisterDoor()
        {
            string key = string.IsNullOrEmpty(doorName) ? gameObject.name : doorName;
            if (doorRegistry.TryGetValue(key, out var registered) && registered == this)
            {
                doorRegistry.Remove(key);
            }
        }

        public void Initialize(string name, DoorState startState = DoorState.Closed)
        {
            UnregisterDoor();
            doorName = name;
            initialState = startState;
            localState = startState;
            if (IsSpawned && IsServer)
            {
                networkState.Value = startState;
            }
            RegisterDoor();
            if (physicalCollider == null) physicalCollider = GetComponent<BoxCollider2D>();
            if (spriteRenderer == null) spriteRenderer = GetComponent<SpriteRenderer>();
            if (shadowCaster == null) shadowCaster = GetComponent<ShadowCaster2D>();
            ApplyState();
        }

        public void SetSprites(Sprite closed, Sprite open)
        {
            closedSprite = closed;
            openSprite = open;
            if (physicalCollider == null) physicalCollider = GetComponent<BoxCollider2D>();
            if (spriteRenderer == null) spriteRenderer = GetComponent<SpriteRenderer>();
            if (shadowCaster == null) shadowCaster = GetComponent<ShadowCaster2D>();
            ApplyState();
        }

        public void SetColors(Color closed, Color open)
        {
            closedColor = closed;
            openColor = open;
            ApplyState();
        }

        /// <summary>
        /// Interaction handler called by PlayerController via unified IInteractable. Routes through the
        /// Host-validated ServerRpc when networked; falls back to a direct local toggle in single-player.
        /// </summary>
        public void Interact(PlayerController player)
        {
            if (IsNodeBControlledDoor)
            {
                if (IsShadeAllowedNodeBBreach(player))
                {
                    StartShadeBreachChannel(player);
                }
                return;
            }

            if (player != null && player.IsMonster && BlocksMonsterInteraction)
            {
                return;
            }

            if (IsSpawned)
            {
                RequestToggleRpc();
            }
            else
            {
                DoorState nextState = localState == DoorState.Closed ? DoorState.Open : DoorState.Closed;
                localState = nextState;
                ApplyState(playFeedback: true);
                TheLastSignal.Systems.NoiseAlertSystem.EmitNoise(transform.position, 7.2f, true, new Color(0.65f, 0.85f, 1.0f, 0.28f), 1.15f);
                Debug.Log($"[DoorController] {doorName} is now {localState} (single-player, local only).");
            }
        }

        /// <summary>
        /// Backward compatibility interaction handler.
        /// </summary>
        public void Interact(GameObject player)
        {
            if (player != null && BlocksMonsterInteraction)
            {
                if ((player.TryGetComponent(out PlayerController pc) && pc.IsMonster) ||
                    player.GetComponent<TheLastSignal.Entities.Monster.ShadeAIController>() != null)
                {
                    return;
                }
            }

            Interact(player != null ? player.GetComponent<PlayerController>() : null);
        }

        /// <summary>
        /// Client entry point for toggling this door. The Host validates that the requesting player is
        /// actually within interaction range (server-computed from the sender's own PlayerObject
        /// position — never trusts a client-supplied position) before applying the change. This is the
        /// ONLY path that may write networkState while networked.
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestToggleRpc(RpcParams rpcParams = default)
        {
            if (TheLastSignal.Core.GameManager.Instance != null && !TheLastSignal.Core.GameManager.Instance.IsPlaying)
            {
                return;
            }

            ulong senderId = rpcParams.Receive.SenderClientId;
            PlayerController senderPlayer = null;
            if (NetworkManager != null &&
                NetworkManager.ConnectedClients.TryGetValue(senderId, out NetworkClient senderClient) &&
                senderClient.PlayerObject != null)
            {
                if (senderClient.PlayerObject.TryGetComponent(out PlayerHealth senderHealth) && !senderHealth.IsAlive)
                {
                    return;
                }
                if (senderClient.PlayerObject.TryGetComponent(out ShadeStunState stun) && stun.IsStunned)
                {
                    return;
                }
                senderClient.PlayerObject.TryGetComponent(out senderPlayer);
                if (BlocksMonsterInteraction && senderPlayer != null && senderPlayer.IsMonster)
                {
                    return;
                }
            }

            if (IsNodeBControlledDoor)
            {
                return;
            }

            if (!IsSenderInRange(senderId))
            {
                Debug.LogWarning($"[DoorController] Rejecting toggle for '{doorName}' from client {senderId}: out of range.");
                return;
            }

            if (!toggleRateLimiter.TryConsume(senderId, Time.unscaledTime))
            {
                return;
            }
            TheLastSignal.Core.GameManager.Instance?.NotifyServerPlayerActivity(senderId);

            DoorState next = networkState.Value == DoorState.Closed ? DoorState.Open : DoorState.Closed;
            if (next == DoorState.Closed && temporaryAutoCloseCoroutine != null)
            {
                StopCoroutine(temporaryAutoCloseCoroutine);
                temporaryAutoCloseCoroutine = null;
            }
            networkState.Value = next;
            Debug.Log($"<color=cyan>[DoorController]</color> {doorName} toggled to {networkState.Value}");
        }

        private void Update()
        {
            if (shadeBreachChanneler != null)
            {
                TickShadeBreachChannel();
            }
        }

        private void StartShadeBreachChannel(PlayerController player)
        {
            if (player == null || shadeBreachChanneler == player) return;
            shadeBreachChanneler = player;
            shadeBreachProgress = 0f;
            shadeBreachDuration = GetShadeBreachDuration();
            nextBreachNoiseTime = Time.unscaledTime;
            EnsureBreachProgressUi();
            if (breachProgressRoot != null)
            {
                breachProgressRoot.SetActive(true);
            }
            UpdateBreachProgressUi(0f);
        }

        private void TickShadeBreachChannel()
        {
            if (shadeBreachChanneler == null ||
                CurrentState == DoorState.Open ||
                PauseMenuUI.IsPaused ||
                SurvivorChatUI.IsTyping ||
                shadeBreachChanneler.IsMovementLocked ||
                !shadeBreachChanneler.IsMonster ||
                (shadeBreachChanneler.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive) ||
                (shadeBreachChanneler.TryGetComponent(out ShadeStunState stun) && stun.IsStunned))
            {
                CancelShadeBreachChannel();
                return;
            }

            if (Keyboard.current == null || !Keyboard.current.eKey.isPressed)
            {
                CancelShadeBreachChannel();
                return;
            }

            float maxAllowed = Mathf.Max(shadeBreachChanneler.InteractionRange + 1.2f, 2.6f);
            Vector2 playerPos = shadeBreachChanneler.transform.position;
            Vector2 anchor = physicalCollider != null ? physicalCollider.ClosestPoint(playerPos) : (Vector2)transform.position;
            if ((playerPos - anchor).sqrMagnitude > maxAllowed * maxAllowed)
            {
                CancelShadeBreachChannel();
                return;
            }

            if (Time.unscaledTime >= nextBreachNoiseTime)
            {
                nextBreachNoiseTime = Time.unscaledTime + 0.65f;
                TheLastSignal.Systems.NoiseAlertSystem.EmitNoise(
                    transform.position, 10.5f, true, new Color(1f, 0.35f, 0.25f, 0.38f), 1.1f);
                if (Application.isPlaying && GameBootstrap.CurrentMode != LaunchMode.DedicatedServer)
                {
                    EnsureAudioSetup();
                    if (sharedCloseClip != null)
                    {
                        TheLastSignal.Core.Audio.ProceduralAudioUtility.PlayWorldOneShot(
                            sharedCloseClip, transform.position, 0.55f, 0.78f, 2.0f, 16.0f);
                    }
                }
            }

            shadeBreachProgress += Time.deltaTime;
            float pct = Mathf.Clamp01(shadeBreachProgress / Mathf.Max(0.2f, shadeBreachDuration));
            UpdateBreachProgressUi(pct);

            if (shadeBreachProgress >= shadeBreachDuration)
            {
                CancelShadeBreachChannel();
                if (IsSpawned)
                {
                    RequestShadeNodeBBreachRpc();
                }
                else
                {
                    ServerOpenTemporarily(8.0f, loudNoise: true);
                }
            }
        }

        private void CancelShadeBreachChannel()
        {
            shadeBreachChanneler = null;
            shadeBreachProgress = 0f;
            if (breachProgressRoot != null)
            {
                breachProgressRoot.SetActive(false);
            }
        }

        private void EnsureBreachProgressUi()
        {
            if (breachProgressRoot != null || GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            breachProgressRoot = new GameObject("ShadeBreachProgressUI", typeof(RectTransform), typeof(Canvas));
            breachProgressRoot.transform.SetParent(transform, false);
            breachProgressRoot.transform.localPosition = new Vector3(0f, 1.05f, 0f);

            Canvas canvas = breachProgressRoot.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingLayerName = "UI";
            canvas.sortingOrder = 55;

            RectTransform rt = breachProgressRoot.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(220f, 38f);
            rt.localScale = new Vector3(0.011f, 0.011f, 1f);

            GameObject bgGo = new GameObject("Bg", typeof(RectTransform), typeof(Image));
            bgGo.transform.SetParent(breachProgressRoot.transform, false);
            RectTransform bgRt = bgGo.GetComponent<RectTransform>();
            bgRt.anchorMin = Vector2.zero;
            bgRt.anchorMax = Vector2.one;
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;
            bgGo.GetComponent<Image>().color = new Color(0.05f, 0.02f, 0.03f, 0.90f);

            GameObject fillGo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fillGo.transform.SetParent(bgGo.transform, false);
            RectTransform fRt = fillGo.GetComponent<RectTransform>();
            fRt.anchorMin = new Vector2(0.04f, 0.14f);
            fRt.anchorMax = new Vector2(0.96f, 0.34f);
            fRt.pivot = new Vector2(0f, 0.5f);
            fRt.offsetMin = Vector2.zero;
            fRt.offsetMax = Vector2.zero;
            breachFillImage = fillGo.GetComponent<Image>();
            breachFillImage.color = new Color(0.95f, 0.24f, 0.20f, 1f);

            GameObject lblGo = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI));
            lblGo.transform.SetParent(bgGo.transform, false);
            RectTransform lRt = lblGo.GetComponent<RectTransform>();
            lRt.anchorMin = new Vector2(0f, 0.38f);
            lRt.anchorMax = Vector2.one;
            lRt.offsetMin = new Vector2(6f, 0f);
            lRt.offsetMax = new Vector2(-6f, -2f);
            breachLabel = lblGo.GetComponent<TextMeshProUGUI>();
            TMP_FontAsset font = VietnameseUiFontUtility.GetSharedFont();
            if (font != null) breachLabel.font = font;
            breachLabel.fontSize = 15f;
            breachLabel.fontStyle = FontStyles.Bold;
            breachLabel.color = new Color(1f, 0.78f, 0.72f, 1f);
            breachLabel.alignment = TextAlignmentOptions.Center;
            breachLabel.textWrappingMode = TextWrappingModes.NoWrap;
            breachProgressRoot.SetActive(false);
        }

        private void UpdateBreachProgressUi(float pct)
        {
            if (breachFillImage != null)
            {
                RectTransform fRt = breachFillImage.rectTransform;
                fRt.anchorMax = new Vector2(Mathf.Lerp(0.04f, 0.96f, pct), 0.34f);
            }
            if (breachLabel != null)
            {
                int p = Mathf.RoundToInt(pct * 100f);
                breachLabel.text = TheLastSignal.Core.GameLocalization.Text($"ĐANG CẠY CỬA ({p}%)...", $"PRYING DOOR ({p}%)...");
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void RequestShadeNodeBBreachRpc(RpcParams rpcParams = default)
        {
            if (TheLastSignal.Core.GameManager.Instance != null && !TheLastSignal.Core.GameManager.Instance.IsPlaying)
            {
                return;
            }
            if (!IsNodeBControlledDoor || BlocksMonsterInteraction)
            {
                return;
            }

            ulong senderId = rpcParams.Receive.SenderClientId;
            if (NetworkManager == null ||
                !NetworkManager.ConnectedClients.TryGetValue(senderId, out NetworkClient senderClient) ||
                senderClient.PlayerObject == null)
            {
                return;
            }

            if (!senderClient.PlayerObject.TryGetComponent(out PlayerController senderPlayer) || !senderPlayer.IsMonster)
            {
                return;
            }
            if (senderPlayer.TryGetComponent(out PlayerHealth health) && !health.IsAlive)
            {
                return;
            }
            if (senderPlayer.TryGetComponent(out ShadeStunState stun) && stun.IsStunned)
            {
                return;
            }
            if (!IsSenderInRange(senderId))
            {
                return;
            }

            ServerOpenTemporarily(8.0f, loudNoise: true);
        }

        private void ServerOpenTemporarily(float openDurationSeconds, bool loudNoise)
        {
            if (temporaryAutoCloseCoroutine != null)
            {
                StopCoroutine(temporaryAutoCloseCoroutine);
                temporaryAutoCloseCoroutine = null;
            }

            if (IsSpawned)
            {
                if (!IsServer) return;
                networkState.Value = DoorState.Open;
            }
            else
            {
                localState = DoorState.Open;
                ApplyState(playFeedback: true);
            }

            TheLastSignal.Systems.NoiseAlertSystem.EmitNoise(
                transform.position,
                loudNoise ? 12.5f : 7.2f,
                true,
                loudNoise ? new Color(1.0f, 0.25f, 0.20f, 0.45f) : new Color(0.65f, 0.85f, 1.0f, 0.28f),
                loudNoise ? 1.35f : 1.15f);

            temporaryAutoCloseCoroutine = StartCoroutine(AutoRecloseDoorAfterDelay(openDurationSeconds));
        }

        private IEnumerator AutoRecloseDoorAfterDelay(float delaySeconds)
        {
            yield return new WaitForSeconds(delaySeconds);
            temporaryAutoCloseCoroutine = null;

            if ((!IsSpawned || IsServer) && CurrentState == DoorState.Open)
            {
                NodeBJunctionTerminal hub = NodeBJunctionTerminal.ActiveInstance;
                if (hub == null || !hub.IsDoorPoweredByActiveRoute(this))
                {
                    SetState(DoorState.Closed);
                }
            }
        }

        private bool IsSenderInRange(ulong clientId)
        {
            if (NetworkManager == null || !NetworkManager.ConnectedClients.TryGetValue(clientId, out NetworkClient client)
                || client.PlayerObject == null)
            {
                return false;
            }

            PlayerController player = client.PlayerObject.GetComponent<PlayerController>();
            float range = (player != null ? player.InteractionRange : 1f) + 1.2f;
            Vector2 senderPos = client.PlayerObject.transform.position;
            Vector2 anchor = physicalCollider != null ? physicalCollider.ClosestPoint(senderPos) : (Vector2)transform.position;
            return (senderPos - anchor).sqrMagnitude <= range * range;
        }

        /// <summary>
        /// Authoritatively breaches/toggles a manual door when triggered by AI Shade on the server/offline.
        /// </summary>
        public void ServerForceToggleByAI()
        {
            if (IsNodeBControlledDoor || BlocksMonsterInteraction) return;

            if (IsSpawned)
            {
                if (!IsServer) return;
                networkState.Value = networkState.Value == DoorState.Closed ? DoorState.Open : DoorState.Closed;
            }
            else
            {
                localState = localState == DoorState.Closed ? DoorState.Open : DoorState.Closed;
                ApplyState(playFeedback: true);
                TheLastSignal.Systems.NoiseAlertSystem.EmitNoise(transform.position, 7.2f, true, new Color(0.65f, 0.85f, 1.0f, 0.28f), 1.15f);
            }
        }

        /// <summary>
        /// Authoritatively overrides a door remotely by the Recon Drone:
        /// - Manual doors toggle Open/Closed permanently until next toggle.
        /// - Node B &amp; Airlock doors open temporarily for 1.5s then auto-close cleanly (if not powered open by Node B).
        /// </summary>
        public bool ServerToggleFromDrone()
        {
            return ServerToggleFromDrone(out _, out _);
        }

        public bool ServerToggleFromDrone(out bool openedTemporarily, out float tempDurationSeconds)
        {
            openedTemporarily = false;
            tempDurationSeconds = 0f;

            if (IsSpawned && !IsServer) return false;

            if (IsDroneTemporaryOpenDoor)
            {
                if (CurrentState == DoorState.Closed)
                {
                    ServerOpenTemporarily(1.5f, loudNoise: false);
                    openedTemporarily = true;
                    tempDurationSeconds = 1.5f;
                    return true;
                }

                // If Airlock door is currently open, allow drone to seal it normally
                if (IsAirlockDoor)
                {
                    SetState(DoorState.Closed);
                    return true;
                }

                // Node B door already temporarily forced open by timer -> refresh 1.5s window
                if (temporaryAutoCloseCoroutine != null)
                {
                    ServerOpenTemporarily(1.5f, loudNoise: false);
                    openedTemporarily = true;
                    tempDurationSeconds = 1.5f;
                    return true;
                }

                // Node B door is currently powered open by the Junction Hub
                return false;
            }

            if (IsSpawned)
            {
                networkState.Value = networkState.Value == DoorState.Closed ? DoorState.Open : DoorState.Closed;
            }
            else
            {
                localState = localState == DoorState.Closed ? DoorState.Open : DoorState.Closed;
                ApplyState(playFeedback: true);
                TheLastSignal.Systems.NoiseAlertSystem.EmitNoise(transform.position, 7.2f, true, new Color(0.65f, 0.85f, 1.0f, 0.28f), 1.15f);
            }

            return true;
        }

        /// <summary>Host-only direct setter, kept for any future Host-side tooling that needs to force a state.</summary>
        public void SetState(DoorState state)
        {
            if (state == DoorState.Closed && temporaryAutoCloseCoroutine != null)
            {
                StopCoroutine(temporaryAutoCloseCoroutine);
                temporaryAutoCloseCoroutine = null;
            }
            if (IsSpawned)
            {
                if (IsServer)
                {
                    networkState.Value = state;
                }
            }
            else
            {
                bool changed = localState != state;
                localState = state;
                ApplyState(playFeedback: hasInitializedVisualState && changed);
            }
        }

        /// <summary>Restores the door back to its initial authored state on session restart.</summary>
        public void ResetDoorState()
        {
            if (temporaryAutoCloseCoroutine != null)
            {
                StopCoroutine(temporaryAutoCloseCoroutine);
                temporaryAutoCloseCoroutine = null;
            }
            shadeBreachChanneler = null;
            shadeBreachProgress = 0f;
            if (breachProgressRoot != null) breachProgressRoot.SetActive(false);

            if (IsSpawned)
            {
                if (IsServer)
                {
                    networkState.Value = initialState;
                }
            }
            else
            {
                localState = initialState;
                ApplyState(playFeedback: false);
            }
        }

        private void HandleNetworkStateChanged(DoorState previous, DoorState current)
        {
            bool isLiveGameplay = TheLastSignal.Core.GameManager.Instance == null || TheLastSignal.Core.GameManager.Instance.IsPlaying;
            bool feedback = previous != current && isLiveGameplay;
            ApplyState(playFeedback: feedback);
            if (IsSpawned && feedback)
            {
                TheLastSignal.Systems.NoiseAlertSystem.EmitNoise(transform.position, 7.2f, true, new Color(0.65f, 0.85f, 1.0f, 0.28f), 1.15f);
            }
        }

        
        private void EnsureAudioSetup()
        {
            if (!Application.isPlaying || GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            if (audioSource == null)
            {
                audioSource = GetComponent<AudioSource>();
                if (audioSource == null)
                {
                    audioSource = gameObject.AddComponent<AudioSource>();
                }
            }

            TheLastSignal.Core.Audio.ProceduralAudioUtility.Configure3DSource(audioSource, 2f, 16f);

            if (sharedOpenClip == null) sharedOpenClip = BuildDoorOpenClip();
            if (sharedCloseClip == null) sharedCloseClip = BuildDoorCloseClip();
        }

        private static Sprite GetSharedVaporSprite()
        {
            if (sharedVaporSprite != null) return sharedVaporSprite;

            const int size = 32;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "SharedDoorVaporTex",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] colors = new Color[size * size];
            Vector2 center = new Vector2((size - 1) * 0.5f, (size - 1) * 0.5f);
            float maxDist = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float norm = Mathf.Clamp01(Vector2.Distance(center, new Vector2(x, y)) / maxDist);
                    float alpha = Mathf.Pow(1f - norm, 2.1f);
                    colors[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            tex.SetPixels(colors);
            tex.Apply();

            sharedVaporSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 32f);
            sharedVaporSprite.hideFlags = HideFlags.HideAndDontSave;
            return sharedVaporSprite;
        }

        private static AudioClip BuildDoorOpenClip()
        {
            const int sampleRate = 22050;
            const float duration = 0.32f;
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];
            float pServo = 0f;
            float lp = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                float latch = t < 0.045f ? Mathf.Sin(2f * Mathf.PI * 240f * t) * Mathf.Exp(-t * 55f) * 0.45f : 0f;
                float hissEnv = Mathf.Clamp01(t / 0.03f) * Mathf.Exp(-Mathf.Max(0f, t - 0.02f) * 7.5f);
                lp = lp * 0.65f + TheLastSignal.Core.Audio.ProceduralAudioUtility.HashNoise(i, 4107u) * 0.35f;
                float hiss = lp * hissEnv * 0.24f;
                pServo += 2f * Mathf.PI * (110f + t * 140f) / sampleRate;
                float servo = Mathf.Sin(pServo) * Mathf.Exp(-t * 9f) * 0.14f;
                data[i] = latch + hiss + servo;
            }

            return TheLastSignal.Core.Audio.ProceduralAudioUtility.BuildClip("DoorOpenSFX", data, sampleRate, 0.004f, 0.02f, 0.78f);
        }

        private static AudioClip BuildDoorCloseClip()
        {
            const int sampleRate = 22050;
            const float duration = 0.28f;
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];
            float lp = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                lp = lp * 0.68f + TheLastSignal.Core.Audio.ProceduralAudioUtility.HashNoise(i, 8219u) * 0.32f;
                float slide = lp * Mathf.Exp(-t * 14f) * 0.16f;
                float slamT = Mathf.Max(0f, t - 0.055f);
                float slam = t >= 0.055f
                    ? (Mathf.Sin(2f * Mathf.PI * 82f * slamT) * 0.55f + Mathf.Sin(2f * Mathf.PI * 195f * slamT) * 0.25f) * Mathf.Exp(-slamT * 24f)
                    : 0f;
                data[i] = slide + slam;
            }

            return TheLastSignal.Core.Audio.ProceduralAudioUtility.BuildClip("DoorCloseSFX", data, sampleRate, 0.004f, 0.015f, 0.80f);
        }

        private static int cachedWallMask = -1;
        private static readonly Collider2D[] clearOfWallsBuffer = new Collider2D[8];

        private static int WallMask => cachedWallMask != -1
            ? cachedWallMask
            : (cachedWallMask = LayerMask.GetMask("Obstacle", "Default"));

        private void PushOverlappingActorsOutOfDoorway()
        {
            if (physicalCollider == null || !Application.isPlaying) return;

            Bounds b = physicalCollider.bounds;
            bool isHorizontalDoor = b.size.x >= b.size.y;
            int wallMask = WallMask;
            Collider2D[] hits = Physics2D.OverlapBoxAll(b.center, b.size, 0f);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider2D hit = hits[i];
                if (hit == null || hit == physicalCollider || hit.isTrigger) continue;
                PlayerController pc = hit.GetComponentInParent<PlayerController>();
                var ai = hit.GetComponentInParent<TheLastSignal.Entities.Monster.ShadeAIController>();
                if (pc == null && ai == null)
                {
                    continue;
                }
                if (IsSpawned)
                {
                    if (pc != null && !pc.IsOwner) continue;
                    if (ai != null && !IsServer) continue;
                }

                Transform root = hit.attachedRigidbody != null ? hit.attachedRigidbody.transform : hit.transform;
                Vector3 pos = root.position;
                Vector3 candidateA = pos;
                Vector3 candidateB = pos;
                if (isHorizontalDoor)
                {
                    float dir = pos.y >= b.center.y ? 1f : -1f;
                    float offset = b.extents.y + hit.bounds.extents.y + 0.08f;
                    candidateA.y = b.center.y + dir * offset;
                    candidateB.y = b.center.y - dir * offset;
                }
                else
                {
                    float dir = pos.x >= b.center.x ? 1f : -1f;
                    float offset = b.extents.x + hit.bounds.extents.x + 0.08f;
                    candidateA.x = b.center.x + dir * offset;
                    candidateB.x = b.center.x - dir * offset;
                }

                Vector3 chosen = pos;
                if (IsClearOfWalls(candidateA, 0.24f, wallMask, root))
                {
                    chosen = candidateA;
                }
                else if (IsClearOfWalls(candidateB, 0.24f, wallMask, root))
                {
                    chosen = candidateB;
                }

                root.position = chosen;
                if (pc != null)
                {
                    pc.SyncLockedAnchor(chosen);
                }
            }
        }

        private bool IsClearOfWalls(Vector2 point, float radius, int wallMask, Transform ignoreRoot)
        {
            var filter = new ContactFilter2D
            {
                useTriggers = false,
                useLayerMask = true,
                layerMask = wallMask
            };
            int cnt = Physics2D.OverlapCircle(point, radius, filter, clearOfWallsBuffer);
            for (int i = 0; i < cnt; i++)
            {
                Collider2D hit = clearOfWallsBuffer[i];
                if (hit == null || hit == physicalCollider) continue;
                if (ignoreRoot != null && hit.transform.IsChildOf(ignoreRoot)) continue;
                if (hit.GetComponentInParent<PlayerController>() != null) continue;
                return false;
            }
            return true;
        }

        private void SpawnVaporParticles()
        {
            if (!Application.isPlaying || GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            Sprite vaporSprite = GetSharedVaporSprite();
            bool isHorizontalDoor = physicalCollider == null || physicalCollider.size.x >= physicalCollider.size.y;
            const int count = 3;
            Color tint = new Color(0.78f, 0.90f, 1.0f, 0.24f);

            for (int i = 0; i < count; i++)
            {
                float side = (i % 2 == 0) ? 1f : -1f;
                float along = (i - 1) * 0.32f + Random.Range(-0.08f, 0.08f);
                Vector3 offset = isHorizontalDoor
                    ? new Vector3(along, side * 0.12f, 0f)
                    : new Vector3(side * 0.12f, along, 0f);

                Vector3 vel = isHorizontalDoor
                    ? new Vector3(Random.Range(-0.12f, 0.12f), side * Random.Range(0.32f, 0.55f), 0f)
                    : new Vector3(side * Random.Range(0.32f, 0.55f), Random.Range(-0.12f, 0.12f), 0f);

                VaporParticle mover = VaporParticle.Acquire();
                mover.transform.position = transform.position + offset;
                mover.transform.localScale = new Vector3(0.24f, 0.24f, 1f);
                mover.SpriteRenderer.sprite = vaporSprite;
                mover.SpriteRenderer.color = tint;
                mover.SpriteRenderer.sortingLayerName = "Obstacles";
                mover.SpriteRenderer.sortingOrder = 10;
                mover.Configure(vel, 0.38f, tint.a);
            }
        }

        /// <summary>
        /// Pooled instead of Instantiate/Destroy per door toggle — same GC-churn fix category as the
        /// flashlight-aim fix in 754f052, just applied to door vapor FX instead.
        /// </summary>
        public class VaporParticle : MonoBehaviour
        {
            private static readonly Stack<VaporParticle> pool = new Stack<VaporParticle>();

            public SpriteRenderer SpriteRenderer { get; private set; }
            private float life = 0.38f;
            private float maxLife = 0.38f;
            private float startAlpha = 0.24f;
            private Vector3 velocity;

            public static VaporParticle Acquire()
            {
                while (pool.Count > 0)
                {
                    VaporParticle candidate = pool.Pop();
                    if (candidate != null)
                    {
                        candidate.gameObject.SetActive(true);
                        return candidate;
                    }
                }

                GameObject go = new GameObject("DoorVaporParticle");
                VaporParticle mover = go.AddComponent<VaporParticle>();
                mover.SpriteRenderer = go.AddComponent<SpriteRenderer>();
                return mover;
            }

            public void Configure(Vector3 vel, float lifetime, float alpha)
            {
                velocity = vel;
                maxLife = Mathf.Max(0.1f, lifetime);
                life = maxLife;
                startAlpha = alpha;
            }

            private void Update()
            {
                life -= Time.deltaTime;
                if (life <= 0f)
                {
                    gameObject.SetActive(false);
                    pool.Push(this);
                    return;
                }

                float norm = life / maxLife;
                transform.position += velocity * (norm * Time.deltaTime);
                transform.localScale += Vector3.one * (Time.deltaTime * 0.45f);
                if (SpriteRenderer != null)
                {
                    Color c = SpriteRenderer.color;
                    c.a = startAlpha * norm * norm;
                    SpriteRenderer.color = c;
                }
            }
        }

        private void ApplyState(bool playFeedback = false)
        {
            bool isOpen = CurrentState == DoorState.Open;

            if (!isOpen && playFeedback)
            {
                PushOverlappingActorsOutOfDoorway();
            }

            if (physicalCollider != null)
            {
                // Physical blocker: when Closed, acts as solid obstacle (isTrigger = false).
                // When Open, acts as passable trigger (isTrigger = true) so player can walk through
                // while still allowing the interaction system to detect and close it via [E].
                physicalCollider.isTrigger = isOpen;
                physicalCollider.enabled = true;
            }

            if (shadowCaster != null)
            {
                shadowCaster.castsShadows = !isOpen;
                shadowCaster.enabled = !isOpen;
            }

            if (spriteRenderer != null)
            {
                if (isOpen && openSprite != null)
                {
                    spriteRenderer.sprite = openSprite;
                    spriteRenderer.color = Color.white;
                }
                else if (!isOpen && closedSprite != null)
                {
                    spriteRenderer.sprite = closedSprite;
                    spriteRenderer.color = Color.white;
                }
                else
                {
                    spriteRenderer.color = isOpen ? openColor : closedColor;
                }
            }

            OnStateChanged?.Invoke(CurrentState);

            if (playFeedback && Application.isPlaying && GameBootstrap.CurrentMode != LaunchMode.DedicatedServer)
            {
                EnsureAudioSetup();
                AudioClip clip = isOpen ? sharedOpenClip : sharedCloseClip;
                if (clip != null)
                {
                    bool burstStacked = Time.unscaledTime - lastGlobalDoorAudioTime < 0.05f;
                    lastGlobalDoorAudioTime = Time.unscaledTime;
                    if (!burstStacked)
                    {
                        TheLastSignal.Core.Audio.ProceduralAudioUtility.PlayWorldOneShot(
                            clip, transform.position, 0.50f, Random.Range(0.96f, 1.04f), 2.0f, 16.0f);
                    }
                }

                if (isOpen)
                {
                    SpawnVaporParticles();
                }
            }
        }
    }
}
