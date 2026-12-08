using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Player;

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
                if (IsNodeBControlledDoor && IsShadeAllowedBlackoutBreach(PlayerController.Local))
                {
                    return CurrentState == DoorState.Open
                        ? TheLastSignal.Core.GameLocalization.Text($"[E] Đóng Cửa {DisplayDoorName}", $"[E] Close {DisplayDoorName} Door")
                        : TheLastSignal.Core.GameLocalization.Text($"[E] Phá Cửa Thoát Node B ({DisplayDoorName})", $"[E] Breach Node B Exit ({DisplayDoorName})");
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

        public bool BlocksMonsterInteraction =>
            blockMonsterInteraction ||
            (!string.IsNullOrEmpty(doorName) &&
             (doorName.IndexOf("Airlock", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
              doorName.IndexOf("Bedroom", System.StringComparison.OrdinalIgnoreCase) >= 0));

        /// <summary>
        /// Prevents The Shade from getting soft-locked inside Node B when the power matrix enters Blackout:
        /// during Blackout_Overload, The Shade can force-open Node B blast doors (except Airlock/Bedroom) to exit.
        /// </summary>
        private bool IsShadeAllowedBlackoutBreach(PlayerController player)
        {
            if (player == null || !player.IsMonster || BlocksMonsterInteraction) return false;
            NodeBJunctionTerminal hub = NodeBJunctionTerminal.ActiveInstance;
            return hub != null && hub.IsBlackout;
        }

        public bool CanInteract(PlayerController player)
        {
            if (IsNodeBControlledDoor)
            {
                return IsShadeAllowedBlackoutBreach(player);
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
            if (IsNodeBControlledDoor && !IsShadeAllowedBlackoutBreach(player))
            {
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

            if (IsNodeBControlledDoor && !IsShadeAllowedBlackoutBreach(senderPlayer))
            {
                return;
            }

            if (!IsSenderInRange(senderId))
            {
                Debug.LogWarning($"[DoorController] Rejecting toggle for '{doorName}' from client {senderId}: out of range.");
                return;
            }

            networkState.Value = networkState.Value == DoorState.Closed ? DoorState.Open : DoorState.Closed;
            Debug.Log($"<color=cyan>[DoorController]</color> {doorName} toggled to {networkState.Value}");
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
        /// Authoritatively toggles a manual door when triggered remotely by the Recon Drone.
        /// Rejects Node-B locked doors; handles both Netcode and offline single-player cleanly.
        /// </summary>
        public bool ServerToggleFromDrone()
        {
            if (IsNodeBControlledDoor)
            {
                return false;
            }

            if (IsSpawned)
            {
                if (!IsServer) return false;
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

        private void PushOverlappingActorsOutOfDoorway()
        {
            if (physicalCollider == null || !Application.isPlaying) return;

            Bounds b = physicalCollider.bounds;
            bool isHorizontalDoor = b.size.x >= b.size.y;
            int wallMask = LayerMask.GetMask("Obstacle", "Default");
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
            Collider2D[] buf = new Collider2D[8];
            int cnt = Physics2D.OverlapCircle(point, radius, filter, buf);
            for (int i = 0; i < cnt; i++)
            {
                if (buf[i] == null || buf[i] == physicalCollider) continue;
                if (ignoreRoot != null && buf[i].transform.IsChildOf(ignoreRoot)) continue;
                if (buf[i].GetComponentInParent<PlayerController>() != null) continue;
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
                GameObject vapor = new GameObject("DoorVaporParticle");
                float side = (i % 2 == 0) ? 1f : -1f;
                float along = (i - 1) * 0.32f + Random.Range(-0.08f, 0.08f);
                Vector3 offset = isHorizontalDoor
                    ? new Vector3(along, side * 0.12f, 0f)
                    : new Vector3(side * 0.12f, along, 0f);
                vapor.transform.position = transform.position + offset;
                vapor.transform.localScale = new Vector3(0.24f, 0.24f, 1f);

                SpriteRenderer sr = vapor.AddComponent<SpriteRenderer>();
                sr.sprite = vaporSprite;
                sr.color = tint;
                sr.sortingLayerName = "Obstacles";
                sr.sortingOrder = 10;

                Vector3 vel = isHorizontalDoor
                    ? new Vector3(Random.Range(-0.12f, 0.12f), side * Random.Range(0.32f, 0.55f), 0f)
                    : new Vector3(side * Random.Range(0.32f, 0.55f), Random.Range(-0.12f, 0.12f), 0f);

                VaporParticle mover = vapor.AddComponent<VaporParticle>();
                mover.Configure(vel, 0.38f, tint.a);
            }
        }

        public class VaporParticle : MonoBehaviour
        {
            private SpriteRenderer sr;
            private float life = 0.38f;
            private float maxLife = 0.38f;
            private float startAlpha = 0.24f;
            private Vector3 velocity;

            public void Configure(Vector3 vel, float lifetime, float alpha)
            {
                velocity = vel;
                maxLife = Mathf.Max(0.1f, lifetime);
                life = maxLife;
                startAlpha = alpha;
            }

            private void Awake()
            {
                sr = GetComponent<SpriteRenderer>();
            }

            private void Update()
            {
                life -= Time.deltaTime;
                if (life <= 0f)
                {
                    Destroy(gameObject);
                    return;
                }

                float norm = life / maxLife;
                transform.position += velocity * (norm * Time.deltaTime);
                transform.localScale += Vector3.one * (Time.deltaTime * 0.45f);
                if (sr != null)
                {
                    Color c = sr.color;
                    c.a = startAlpha * norm * norm;
                    sr.color = c;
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
