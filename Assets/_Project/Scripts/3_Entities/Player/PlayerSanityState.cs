using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Per-Survivor replicated sanity value. Written ONLY by SanitySystem (server-side, via
    /// ServerSetSanity) — mirrors PlayerHealth's shape (NetworkVariable&lt;float&gt;, Server write,
    /// Everyone read) rather than NetworkGameState's singleton pattern, because sanity is per-player
    /// state exactly like health, not session-wide state like the objective phase or evac timer. The
    /// Shade has no sanity (see SanitySystem); this component is still present on every player so it can
    /// be added/removed uniformly by PlayerSpawner without special-casing a slot.
    /// </summary>
    public class PlayerSanityState : NetworkBehaviour
    {
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        /// <summary>All currently active instances — SanitySystem iterates this instead of doing its
        /// own FindObjectsByType every 0.5s tick.</summary>
        private static readonly List<PlayerSanityState> activeStates = new List<PlayerSanityState>();
        public static IReadOnlyList<PlayerSanityState> ActiveStates => activeStates;

        private readonly NetworkVariable<float> sanity = new NetworkVariable<float>(
            100f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<sbyte> sanityTrend = new NetworkVariable<sbyte>(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private float offlineSanity = 100f;
        private sbyte offlineSanityTrend = 0;
        private bool hasPendingReconnectSanity = false;

        /// <summary>Invoked on every peer whenever the replicated (or offline) sanity value changes.</summary>
        public event Action<float> OnSanityChanged;

        public float Sanity => IsNetworkSessionActive && IsSpawned ? sanity.Value : offlineSanity;
        public sbyte SanityTrend => IsNetworkSessionActive && IsSpawned ? sanityTrend.Value : offlineSanityTrend;

        /// <summary>Stable per-player id SanitySystem/threshold events key off.</summary>
        public ulong PlayerId => IsNetworkSessionActive && IsSpawned
            ? OwnerClientId
            : unchecked((ulong)(uint)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this));

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            sanity.OnValueChanged += HandleNetworkSanityChanged;

            if (IsServer && !hasPendingReconnectSanity)
            {
                sanity.Value = 100f;
                sanityTrend.Value = 0;
            }

            OnSanityChanged?.Invoke(Sanity);
        }

        public override void OnNetworkDespawn()
        {
            hasPendingReconnectSanity = false;
            sanity.OnValueChanged -= HandleNetworkSanityChanged;
            base.OnNetworkDespawn();
        }

        private void OnEnable()
        {
            if (!activeStates.Contains(this))
            {
                activeStates.Add(this);
            }
        }

        private void OnDisable()
        {
            activeStates.Remove(this);
        }

        public override void OnDestroy()
        {
            activeStates.Remove(this);
            base.OnDestroy();
        }

        private void Start()
        {
            if (!IsNetworkSessionActive)
            {
                offlineSanity = 100f;
                offlineSanityTrend = 0;
                OnSanityChanged?.Invoke(offlineSanity);
            }
        }

        /// <summary>Server-only (and the offline-fallback writer). Called by SanitySystem every tick.</summary>
        public void ServerSetSanity(float value)
        {
            if (IsNetworkSessionActive)
            {
                if (!IsServer)
                {
                    Debug.LogWarning("[PlayerSanityState] ServerSetSanity called on a non-server peer; ignored.");
                    return;
                }

                sanity.Value = value;
            }
            else
            {
                offlineSanity = value;
                OnSanityChanged?.Invoke(offlineSanity);
            }
        }

        /// <summary>Server-only (or offline) writer for replicated SanityTrend (-2..+2).</summary>
        public void ServerSetSanityTrend(sbyte trend)
        {
            if (IsNetworkSessionActive)
            {
                if (!IsServer) return;
                if (sanityTrend.Value != trend)
                {
                    sanityTrend.Value = trend;
                }
            }
            else if (offlineSanityTrend != trend)
            {
                offlineSanityTrend = trend;
            }
        }

        /// <summary>
        /// Server-only (or offline) relative sanity adjustment used for burst drains (hits, witness)
        /// and morale recovery (station repair, revive).
        /// </summary>
        public void ServerAdjustSanity(float delta, float maxSanity = 100f)
        {
            if (Mathf.Approximately(delta, 0f)) return;
            if (IsNetworkSessionActive && !IsServer) return;

            float clampedMax = Mathf.Max(1f, maxSanity);
            float next = Mathf.Clamp(Sanity + delta, 0f, clampedMax);
            ServerSetSanity(next);
        }

        /// <summary>
        /// Resets to full sanity on session start/restart, mirroring PlayerHealth.ResetHealth() exactly:
        /// called from PlayerController.ResetState() on every peer, but only ever writes the
        /// NetworkVariable when this peer is actually authoritative (quietly no-ops otherwise — a real
        /// client calling this for its own locally-owned object on spawn is expected, not a misuse, so
        /// unlike ServerSetSanity it does not warn).
        /// </summary>
        public void ServerRestoreSanity(float savedSanity)
        {
            if (IsNetworkSessionActive && !IsServer) return;
            hasPendingReconnectSanity = true;
            ServerSetSanity(Mathf.Clamp(savedSanity, 0f, 100f));
            ServerSetSanityTrend(0);
        }

        public void ResetSanity()
        {
            hasPendingReconnectSanity = false;
            if (IsNetworkSessionActive)
            {
                if (IsServer)
                {
                    sanity.Value = 100f;
                    sanityTrend.Value = 0;
                }
            }
            else
            {
                offlineSanity = 100f;
                offlineSanityTrend = 0;
                OnSanityChanged?.Invoke(offlineSanity);
            }
        }

        private void HandleNetworkSanityChanged(float previous, float current)
        {
            OnSanityChanged?.Invoke(current);
        }
    }
}
