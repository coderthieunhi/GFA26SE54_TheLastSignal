using System;
using Unity.Netcode;
using UnityEngine;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Replicated, time-limited stun state for The Shade. Triggered by Logistics' EMP Stun ability
    /// (and extensible to other stun sources). Tracks both the boolean stun flag and remaining
    /// duration across networked and offline sessions, raising events for visuals, audio, and HUD.
    /// </summary>
    public class ShadeStunState : NetworkBehaviour
    {
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        private readonly NetworkVariable<bool> isStunned = new NetworkVariable<bool>(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<float> stunRemaining = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private float serverStunRemaining;
        private float stunNetSyncTimer;
        private float offlineStunRemaining;
        private bool offlineStunned;

        /// <summary>Raised on every peer whenever the stun flag changes (not every tick).</summary>
        public event Action<bool> OnStunStateChanged;

        /// <summary>Raised on every peer at the moment a stun hit lands (passes duration in seconds).</summary>
        public event Action<float> OnStunApplied;

        public bool IsStunned => IsNetworkSessionActive && IsSpawned ? isStunned.Value : offlineStunned;
        public float StunRemaining => IsNetworkSessionActive && IsSpawned ? Mathf.Max(0f, stunRemaining.Value) : Mathf.Max(0f, offlineStunRemaining);

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            isStunned.OnValueChanged += HandleStunChanged;
        }

        public override void OnNetworkDespawn()
        {
            isStunned.OnValueChanged -= HandleStunChanged;
            base.OnNetworkDespawn();
        }

        private void Update()
        {
            if (IsNetworkSessionActive)
            {
                if (!IsServer || !isStunned.Value)
                {
                    return;
                }

                serverStunRemaining -= Time.deltaTime;
                if (serverStunRemaining <= 0f)
                {
                    serverStunRemaining = 0f;
                    stunNetSyncTimer = 0f;
                    stunRemaining.Value = 0f;
                    isStunned.Value = false;
                }
                else
                {
                    stunNetSyncTimer += Time.deltaTime;
                    if (stunNetSyncTimer >= 0.1f)
                    {
                        stunNetSyncTimer = 0f;
                        stunRemaining.Value = serverStunRemaining;
                    }
                }
            }
            else if (offlineStunned)
            {
                offlineStunRemaining -= Time.deltaTime;
                if (offlineStunRemaining <= 0f)
                {
                    offlineStunRemaining = 0f;
                    offlineStunned = false;
                    OnStunStateChanged?.Invoke(false);
                }
            }
        }

        /// <summary>Server-only (or offline). Applies or refreshes stun for <paramref name="durationSeconds"/>.</summary>
        public void ServerApplyStun(float durationSeconds)
        {
            if (durationSeconds <= 0f)
            {
                return;
            }

            if (IsNetworkSessionActive)
            {
                if (!IsServer)
                {
                    return;
                }

                serverStunRemaining = Mathf.Max(serverStunRemaining, durationSeconds);
                stunRemaining.Value = serverStunRemaining;
                isStunned.Value = true;
                NotifyStunAppliedClientRpc(durationSeconds);
            }
            else
            {
                bool wasStunned = offlineStunned;
                offlineStunRemaining = Mathf.Max(offlineStunRemaining, durationSeconds);
                offlineStunned = true;
                if (!wasStunned)
                {
                    OnStunStateChanged?.Invoke(true);
                }
                OnStunApplied?.Invoke(durationSeconds);
            }
        }

        /// <summary>Server-only (or offline). Clears any active stun immediately (e.g., on match reset).</summary>
        public void ServerClearStun()
        {
            if (IsNetworkSessionActive)
            {
                if (!IsServer)
                {
                    return;
                }

                serverStunRemaining = 0f;
                stunRemaining.Value = 0f;
                isStunned.Value = false;
            }
            else
            {
                bool wasStunned = offlineStunned;
                offlineStunRemaining = 0f;
                offlineStunned = false;
                if (wasStunned)
                {
                    OnStunStateChanged?.Invoke(false);
                }
            }
        }

        [ClientRpc]
        private void NotifyStunAppliedClientRpc(float durationSeconds)
        {
            OnStunApplied?.Invoke(durationSeconds);
        }

        private void HandleStunChanged(bool previous, bool current)
        {
            OnStunStateChanged?.Invoke(current);
        }
    }
}
