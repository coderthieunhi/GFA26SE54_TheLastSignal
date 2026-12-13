using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using TheLastSignal.Core;
using TheLastSignal.Entities.Player;
using TheLastSignal.UI;

namespace TheLastSignal.Systems.Comms
{
    /// <summary>
    /// Network-synchronized communication agent attached to each Player entity.
    /// Handles Server-authoritative routing of global text chat and voice packets.
    /// Strictly excludes The Shade role from sending or receiving radio transmissions (ARCHITECTURE_RULES Rule 5).
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    public class SurvivorCommsAgent : NetworkBehaviour
    {
        [Header("Offline Voice Options")]
        [SerializeField] private bool enableOfflineMicLoopback = false;

        private PlayerController playerController;
        private PlayerHealth playerHealth;
        private PlayerRole playerRole;
        private PlayerVoiceEmitter voiceEmitter;
        private VoiceRecorder voiceRecorder;

        private bool wasPttPressedLastFrame = false;
        private bool wasLocalPttUiActive = false;
        private float lastTauntTime = -999f;
        private float lastServerTauntTime = -999f;

        public const float TauntCooldownSeconds = 6.0f;
        public const int TauntPresetCount = 5;

        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        // Static Events for UI and Audio listeners across all peers
        public static event Action<string, string, int> OnGlobalChatMessageReceived;
        public static event Action<bool, int, byte> OnTauntReceived;
        public static event Action<SurvivorCommsAgent, bool, float> OnGlobalVoiceStateChanged;
        public static event Action<string> OnCommsBlocked;

        public float TauntCooldownRemaining => Mathf.Max(0f, TauntCooldownSeconds - (Time.unscaledTime - lastTauntTime));

        public PlayerController Controller
        {
            get
            {
                if (playerController == null) playerController = GetComponent<PlayerController>();
                return playerController;
            }
        }

        public PlayerVoiceEmitter Emitter
        {
            get
            {
                if (voiceEmitter == null) voiceEmitter = GetComponent<PlayerVoiceEmitter>();
                return voiceEmitter;
            }
        }

        public bool IsMonster
        {
            get
            {
                if (playerController == null) playerController = GetComponent<PlayerController>();
                return playerController != null && playerController.IsMonster;
            }
        }

        private void Awake()
        {
            playerController = GetComponent<PlayerController>();
            playerHealth = GetComponent<PlayerHealth>();
            playerRole = GetComponent<PlayerRole>();

            voiceEmitter = GetComponent<PlayerVoiceEmitter>();
            if (voiceEmitter == null)
            {
                voiceEmitter = gameObject.AddComponent<PlayerVoiceEmitter>();
            }

            voiceEmitter.OnSpeakingStateChanged += HandleRemoteSpeakingStateChanged;
            if (playerHealth != null)
            {
                playerHealth.OnLifeStateChanged += HandlePlayerLifeStateChanged;
            }
        }

        private void HandlePlayerLifeStateChanged(PlayerLifeState newState)
        {
            if (newState != PlayerLifeState.Alive)
            {
                voiceEmitter?.StopVoice();
            }
        }

        private void HandleRemoteSpeakingStateChanged(bool speaking, float level)
        {
            OnGlobalVoiceStateChanged?.Invoke(this, speaking, level);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            if (IsOwner)
            {
                InitializeVoiceRecorder();
            }
        }

        private void Start()
        {
            // Single-player / offline fallback: Owner of the single local player
            if (!IsNetworkSessionActive && voiceRecorder == null)
            {
                InitializeVoiceRecorder();
            }
        }

        private void InitializeVoiceRecorder()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                return;
            }

            if (voiceRecorder == null)
            {
                voiceRecorder = new VoiceRecorder();
                voiceRecorder.OnVoiceChunkReady += HandleLocalVoiceChunkReady;
            }
        }

        public override void OnNetworkDespawn()
        {
            DisposeVoiceRecorder();
            base.OnNetworkDespawn();
        }

        public override void OnDestroy()
        {
            if (playerHealth != null)
            {
                playerHealth.OnLifeStateChanged -= HandlePlayerLifeStateChanged;
            }
            if (voiceEmitter != null)
            {
                voiceEmitter.OnSpeakingStateChanged -= HandleRemoteSpeakingStateChanged;
            }
            DisposeVoiceRecorder();
            base.OnDestroy();
        }

        private void DisposeVoiceRecorder()
        {
            if (voiceRecorder != null)
            {
                voiceRecorder.OnVoiceChunkReady -= HandleLocalVoiceChunkReady;
                voiceRecorder.Dispose();
                voiceRecorder = null;
            }
        }

        public bool IsPlayerIncapacitated => playerHealth != null && !playerHealth.IsAlive;

        private float lastServerChatTime = -10f;

        private bool CanTransmitNow()
        {
            if (RoomLobbyUI.IsLobbyVisible) return false;
            if (PauseMenuUI.IsPaused) return false;
            if (HUDManager.IsEndMatchVisible) return false;
            if (HUDManager.IsAnyGameplayModalOpen) return false;
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return false;
            if (IsMonster || IsPlayerIncapacitated) return false;
            return true;
        }

        private void Update()
        {
            bool isLocal = !IsNetworkSessionActive || (IsSpawned && IsOwner);
            if (!isLocal) return;

            bool isTyping = SurvivorChatUI.IsTyping;
            bool allowPtt = !isTyping && CanTransmitNow();

            // Update voice recording capture
            if (voiceRecorder != null)
            {
                voiceRecorder.Update(allowPtt);

                if (voiceRecorder.IsPushToTalkActive)
                {
                    wasLocalPttUiActive = true;
                    OnGlobalVoiceStateChanged?.Invoke(this, true, voiceRecorder.CurrentVoiceLevel);
                }
                else if (wasLocalPttUiActive)
                {
                    wasLocalPttUiActive = false;
                    OnGlobalVoiceStateChanged?.Invoke(this, false, 0f);
                }
            }

            // Provide clear feedback if player tries Push-to-Talk while disallowed
            bool pttKeyPressed = !isTyping && !RoomLobbyUI.IsLobbyVisible &&
                                 (GameManager.Instance == null || GameManager.Instance.IsPlaying) &&
                                 Keyboard.current != null && Keyboard.current.vKey.isPressed;
            if (pttKeyPressed && !wasPttPressedLastFrame)
            {
                if (IsMonster)
                {
                    TriggerCommsBlockedFeedback(TheLastSignal.Core.GameLocalization.Text(
                        "THE SHADE KHÔNG CÓ BỘ ĐÀM // KHÔNG THỂ BẬT MIC",
                        "THE SHADE HAS NO RADIO // VOICE TRANSMISSION UNAVAILABLE"));
                }
                else if (IsPlayerIncapacitated)
                {
                    TriggerCommsBlockedFeedback(TheLastSignal.Core.GameLocalization.Text(
                        "MẤT TÍN HIỆU // KHÔNG THỂ LIÊN LẠC LÚC NÀY",
                        "SIGNAL LOST // COMMS UNAVAILABLE"));
                }
            }
            wasPttPressedLastFrame = pttKeyPressed;
        }

        private void HandleLocalVoiceChunkReady(byte[] pcmData, int sampleCount, int sampleRate, float rms)
        {
            if (!CanTransmitNow()) return;

            if (IsNetworkSessionActive)
            {
                if (IsSpawned)
                {
                    SubmitVoicePacketServerRpc(pcmData, sampleCount, sampleRate);
                }
            }
            else if (enableOfflineMicLoopback && voiceEmitter != null)
            {
                float[] samples = VoiceAudioSynthesizer.Pcm16ToFloat(pcmData, pcmData.Length);
                voiceEmitter.PlayVoiceChunk(samples, sampleRate);
            }
        }

        public void TriggerCommsBlockedFeedback(string reason)
        {
            OnCommsBlocked?.Invoke(reason);
        }

        // =====================================================================
        // TEXT CHAT TRANSMISSION
        // =====================================================================

        /// <summary>
        /// Submits a global text chat message.
        /// Rejects transmission if local player is The Shade or incapacitated.
        /// </summary>
        public void SendChatMessage(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            if (RoomLobbyUI.IsLobbyVisible) return;
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;

            if (IsMonster)
            {
                TriggerCommsBlockedFeedback(TheLastSignal.Core.GameLocalization.Text(
                    "THE SHADE KHÔNG CÓ BỘ ĐÀM // KHÔNG THỂ GỬI TIN NHẮN",
                    "THE SHADE HAS NO RADIO // TEXT CHAT UNAVAILABLE"));
                return;
            }

            if (IsPlayerIncapacitated)
            {
                TriggerCommsBlockedFeedback(TheLastSignal.Core.GameLocalization.Text(
                    "MẤT TÍN HIỆU // KHÔNG THỂ LIÊN LẠC LÚC NÀY",
                    "SIGNAL LOST // COMMS UNAVAILABLE"));
                return;
            }

            // Clean message
            string cleanMsg = message.Trim();
            if (cleanMsg.Length > 120)
            {
                cleanMsg = cleanMsg.Substring(0, 120);
            }

            if (IsNetworkSessionActive && IsSpawned)
            {
                SubmitChatMessageServerRpc(cleanMsg);
            }
            else
            {
                // Single-player / offline delivery
                string senderTag = GetCanonicalSenderTag();
                int slot = playerController != null ? playerController.SlotIndex : 0;
                OnGlobalChatMessageReceived?.Invoke(senderTag, cleanMsg, slot);
            }
        }

        [ServerRpc]
        private void SubmitChatMessageServerRpc(string message, ServerRpcParams rpcParams = default)
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;

            // Strict Server-Authoritative check: Reject if sender is Monster or dead/downed
            if ((playerController != null && playerController.IsMonster) || IsPlayerIncapacitated)
            {
                Debug.LogWarning($"<color=orange>[SurvivorCommsAgent]</color> Server rejected chat from ineligible sender (ClientId={rpcParams.Receive.SenderClientId}).");
                return;
            }

            if (string.IsNullOrWhiteSpace(message)) return;
            if (Time.unscaledTime - lastServerChatTime < 0.65f) return;
            lastServerChatTime = Time.unscaledTime;
            GameManager.Instance?.NotifyServerPlayerActivity(rpcParams.Receive.SenderClientId);

            string cleanMsg = message.Trim();
            if (cleanMsg.Length > 120)
            {
                cleanMsg = cleanMsg.Substring(0, 120);
            }

            string senderTag = GetCanonicalSenderTag();
            string roleStr = playerController != null && playerController.TryGetComponent(out PlayerRole pr)
                ? pr.Role.ToString()
                : "Survivor";
            int slot = playerController != null ? playerController.SlotIndex : 0;
            GameManager.Instance?.RecordMatchChatLog("TEAM", senderTag, roleStr, cleanMsg);

            // Hidden Information (Rule 5): Filter recipients so The Shade client NEVER receives human radio comms
            List<ulong> survivorClientIds = GetSurvivorClientIds();
            ulong senderId = rpcParams.Receive.SenderClientId;
            if (!survivorClientIds.Contains(senderId))
            {
                survivorClientIds.Add(senderId);
            }

            if (survivorClientIds.Count == 0) return;

            ClientRpcParams targetParams = new ClientRpcParams
            {
                Send = new ClientRpcSendParams
                {
                    TargetClientIds = survivorClientIds
                }
            };

            ReceiveChatMessageClientRpc(senderTag, cleanMsg, slot, targetParams);
        }

        [ClientRpc]
        private void ReceiveChatMessageClientRpc(string senderName, string message, int slotIndex, ClientRpcParams clientRpcParams = default)
        {
            // Client-side guard (defense-in-depth): filter against the LOCAL player's Monster state
            if (PlayerController.Local != null && PlayerController.Local.IsMonster) return;

            OnGlobalChatMessageReceived?.Invoke(senderName, message, slotIndex);
        }

        // =====================================================================
        // CROSS-TEAM PRESET TAUNT CHANNEL (ZERO TACTICAL LEAK)
        // =====================================================================

        public static string GetLocalizedTauntPhrase(bool isMonster, byte tauntIndex)
        {
            int idx = Mathf.Clamp(tauntIndex, 0, TauntPresetCount - 1);
            if (isMonster)
            {
                return idx switch
                {
                    0 => GameLocalization.Text("Ta nghe tiếng bước chân...", "I hear footsteps..."),
                    1 => GameLocalization.Text("Ánh đèn đó không cứu được ngươi đâu...", "That light won't save you..."),
                    2 => GameLocalization.Text("Đừng quay đầu lại.", "Don't look behind you."),
                    3 => GameLocalization.Text("Chạy nhanh lên.", "Run faster."),
                    _ => GameLocalization.Text("Bóng tối đang chờ ngươi...", "The darkness is waiting...")
                };
            }

            return idx switch
            {
                0 => GameLocalization.Text("Lộ mặt ra đi, bóng tối!", "Come out of the shadows!"),
                1 => GameLocalization.Text("Đèn sáng quá hả?", "Too bright for you?"),
                2 => GameLocalization.Text("Chậm quá rồi đấy!", "Too slow!"),
                3 => GameLocalization.Text("Hụt rồi nhé!", "Missed me!"),
                _ => GameLocalization.Text("Bắt được tôi đi!", "Catch me if you can!")
            };
        }

        public void SendTaunt(byte tauntIndex)
        {
            if (RoomLobbyUI.IsLobbyVisible) return;
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;

            if (IsPlayerIncapacitated)
            {
                TriggerCommsBlockedFeedback(GameLocalization.Text(
                    "MẤT TÍN HIỆU // KHÔNG THỂ KHIÊU KHÍCH LÚC NÀY",
                    "SIGNAL LOST // CANNOT TAUNT NOW"));
                return;
            }

            float cd = TauntCooldownRemaining;
            if (cd > 0.05f)
            {
                TriggerCommsBlockedFeedback(GameLocalization.Text(
                    $"Đang hồi khiêu khích ({cd:0.0}s)",
                    $"Taunt cooldown ({cd:0.0}s)"));
                return;
            }

            byte clampedIdx = (byte)Mathf.Clamp(tauntIndex, 0, TauntPresetCount - 1);
            lastTauntTime = Time.unscaledTime;

            if (IsNetworkSessionActive && IsSpawned)
            {
                SubmitTauntServerRpc(clampedIdx);
            }
            else
            {
                int slot = playerController != null ? playerController.SlotIndex : 0;
                OnTauntReceived?.Invoke(IsMonster, slot, clampedIdx);
            }
        }

        [ServerRpc]
        private void SubmitTauntServerRpc(byte tauntIndex, ServerRpcParams rpcParams = default)
        {
            if (IsPlayerIncapacitated || tauntIndex >= TauntPresetCount) return;

            if ((Time.unscaledTime - lastServerTauntTime) < (TauntCooldownSeconds - 0.5f))
            {
                return;
            }

            lastServerTauntTime = Time.unscaledTime;
            int slot = playerController != null ? playerController.SlotIndex : 0;
            string senderTag = GetCanonicalSenderTag();
            string roleStr = IsMonster
                ? "Shade"
                : (playerController != null && playerController.TryGetComponent(out PlayerRole pr) ? pr.Role.ToString() : "Survivor");
            string tauntMsg = GetLocalizedTauntPhrase(IsMonster, tauntIndex);
            GameManager.Instance?.RecordMatchChatLog("GLOBAL", senderTag, roleStr, tauntMsg);
            ReceiveTauntClientRpc(IsMonster, slot, tauntIndex);
        }

        [ClientRpc]
        private void ReceiveTauntClientRpc(bool isFromMonster, int slotIndex, byte tauntIndex)
        {
            OnTauntReceived?.Invoke(isFromMonster, slotIndex, tauntIndex);
        }

        // =====================================================================
        // VOICE CHAT TRANSMISSION
        // =====================================================================

        [ServerRpc(Delivery = RpcDelivery.Unreliable)]
        private void SubmitVoicePacketServerRpc(byte[] voiceData, int sampleCount, int sampleRate, ServerRpcParams rpcParams = default)
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;

            // Strict Server-Authoritative check: Reject if sender is Monster or incapacitated
            if ((playerController != null && playerController.IsMonster) || IsPlayerIncapacitated)
            {
                return;
            }

            if (voiceData == null || voiceData.Length < 2 || (voiceData.Length & 1) != 0 || voiceData.Length > 8192)
            {
                return;
            }
            if (sampleRate < 8000 || sampleRate > 48000)
            {
                return;
            }

            ulong senderClientId = rpcParams.Receive.SenderClientId;

            // Target ONLY survivors, excluding the sender itself
            List<ulong> survivorClientIds = GetSurvivorClientIds(senderClientId);
            if (survivorClientIds.Count == 0) return;

            ClientRpcParams targetParams = new ClientRpcParams
            {
                Send = new ClientRpcSendParams
                {
                    TargetClientIds = survivorClientIds
                }
            };

            ReceiveVoicePacketClientRpc(voiceData, sampleCount, sampleRate, targetParams);
        }

        [ClientRpc(Delivery = RpcDelivery.Unreliable)]
        private void ReceiveVoicePacketClientRpc(byte[] voiceData, int sampleCount, int sampleRate, ClientRpcParams clientRpcParams = default)
        {
            // Client-side guard: local Monster cannot hear human radio
            if (PlayerController.Local != null && PlayerController.Local.IsMonster) return;
            if (voiceData == null || voiceData.Length < 2 || (voiceData.Length & 1) != 0 || voiceData.Length > 8192) return;
            if (sampleRate < 8000 || sampleRate > 48000) return;

            float[] samples = VoiceAudioSynthesizer.Pcm16ToFloat(voiceData, voiceData.Length);
            if (voiceEmitter != null)
            {
                voiceEmitter.PlayVoiceChunk(samples, sampleRate);
            }
        }

        // =====================================================================
        // RECIPIENT FILTERING HELPERS (RULE 5)
        // =====================================================================

        private readonly List<ulong> cachedSurvivorIds = new List<ulong>(4);

        private List<ulong> GetSurvivorClientIds(ulong excludeClientId = ulong.MaxValue)
        {
            cachedSurvivorIds.Clear();
            if (NetworkManager.Singleton == null) return cachedSurvivorIds;

            // 1. Check active PlayerHealth instances without scene-wide FindObjectsByType
            var activePlayers = PlayerHealth.ActivePlayers;
            for (int i = 0; i < activePlayers.Count; i++)
            {
                PlayerHealth ph = activePlayers[i];
                if (ph == null) continue;
                if (!ph.TryGetComponent(out PlayerController pc) || !pc.IsSpawned || pc.IsMonster) continue;

                ulong ownerId = pc.OwnerClientId;
                if (ownerId != excludeClientId && !cachedSurvivorIds.Contains(ownerId))
                {
                    cachedSurvivorIds.Add(ownerId);
                }
            }

            // 2. Check ConnectedClientsList for spawned non-Monster PlayerObjects
            IReadOnlyList<NetworkClient> clients = NetworkManager.Singleton.ConnectedClientsList;
            for (int i = 0; i < clients.Count; i++)
            {
                NetworkClient c = clients[i];
                if (c.ClientId == excludeClientId) continue;

                if (c.PlayerObject == null || !c.PlayerObject.TryGetComponent(out PlayerController ctrl) || ctrl.IsMonster)
                {
                    continue;
                }

                if (!cachedSurvivorIds.Contains(c.ClientId))
                {
                    cachedSurvivorIds.Add(c.ClientId);
                }
            }

            return cachedSurvivorIds;
        }

        public string GetCanonicalSenderTag()
        {
            if (playerController != null && playerController.IsMonster) return "ROLE:Shade";
            if (playerRole != null) return $"ROLE:{playerRole.Role}";
            return "ROLE:Crew";
        }

        public static string LocalizeSenderDisplay(string rawSender, int slotIndex)
        {
            if (!string.IsNullOrEmpty(rawSender) && rawSender.StartsWith("ROLE:", StringComparison.Ordinal))
            {
                string key = rawSender.Substring(5);
                return $"P{slotIndex + 1} - {GameLocalization.LocalizeRoleKey(key)}";
            }
            return string.IsNullOrEmpty(rawSender)
                ? $"P{slotIndex + 1} - {GameLocalization.LocalizeRoleKey("Crew")}"
                : rawSender;
        }

        public string GetFormattedSenderName()
        {
            int slot = playerController != null ? playerController.SlotIndex : 0;
            string roleTitle = GetRoleTitle();
            return $"P{slot + 1} - {roleTitle}";
        }

        public string GetRoleTitle()
        {
            if (playerController != null && playerController.IsMonster) return "The Shade";

            if (playerRole != null)
            {
                return GameLocalization.LocalizeRole(playerRole.Role);
            }

            return GameLocalization.Text("Phi Hành Đoàn", "Crew");
        }
    }
}
