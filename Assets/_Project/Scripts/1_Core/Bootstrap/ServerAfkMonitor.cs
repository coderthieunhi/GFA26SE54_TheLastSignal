using System;
using System.Collections.Generic;
using UnityEngine;

namespace TheLastSignal.Core.Bootstrap
{
    /// <summary>
    /// Server-side AFK monitor for connected match participants.
    /// Tracks position deltas and explicit gameplay actions; flags idle players after threshold
    /// so match telemetry and scoring can prevent passive farming / AFK abuse.
    /// </summary>
    public class ServerAfkMonitor
    {
        private sealed class TrackedClient
        {
            public Vector2 LastPosition;
            public bool HasPosition;
            public float IdleSeconds;
            public bool Warned;
            public bool FlaggedAfk;
        }

        private readonly float warnThresholdSeconds;
        private readonly float afkThresholdSeconds;
        private readonly float moveThresholdSqr;
        private readonly Dictionary<ulong, TrackedClient> tracked = new Dictionary<ulong, TrackedClient>();

        public event Action<ulong> PlayerAfkWarning;
        public event Action<ulong> PlayerFlaggedAfk;

        public ServerAfkMonitor(float warnThresholdSeconds = 60f, float afkThresholdSeconds = 90f, float moveEpsilon = 0.35f)
        {
            this.warnThresholdSeconds = Mathf.Max(5f, warnThresholdSeconds);
            this.afkThresholdSeconds = Mathf.Max(this.warnThresholdSeconds + 5f, afkThresholdSeconds);
            this.moveThresholdSqr = moveEpsilon * moveEpsilon;
        }

        public int AfkCount
        {
            get
            {
                int count = 0;
                foreach (var kv in tracked)
                {
                    if (kv.Value.FlaggedAfk) count++;
                }
                return count;
            }
        }

        public bool IsAfk(ulong clientId)
        {
            return tracked.TryGetValue(clientId, out var state) && state.FlaggedAfk;
        }

        public void MarkActivity(ulong clientId)
        {
            if (!tracked.TryGetValue(clientId, out var state))
            {
                state = new TrackedClient();
                tracked[clientId] = state;
            }
            state.IdleSeconds = 0f;
            state.Warned = false;
            state.FlaggedAfk = false;
        }

        public void SamplePlayer(ulong clientId, Vector2 worldPosition, bool exemptFromAfk, float deltaTime)
        {
            if (!tracked.TryGetValue(clientId, out var state))
            {
                state = new TrackedClient { LastPosition = worldPosition, HasPosition = true };
                tracked[clientId] = state;
                return;
            }

            if (exemptFromAfk)
            {
                state.IdleSeconds = 0f;
                state.Warned = false;
                state.FlaggedAfk = false;
                state.LastPosition = worldPosition;
                state.HasPosition = true;
                return;
            }

            if (state.HasPosition)
            {
                float sqrDist = (worldPosition - state.LastPosition).sqrMagnitude;
                if (sqrDist >= moveThresholdSqr)
                {
                    state.LastPosition = worldPosition;
                    state.IdleSeconds = 0f;
                    state.Warned = false;
                    state.FlaggedAfk = false;
                    return;
                }
            }
            else
            {
                state.LastPosition = worldPosition;
                state.HasPosition = true;
                return;
            }

            state.IdleSeconds += Mathf.Max(0f, deltaTime);
            if (!state.Warned && state.IdleSeconds >= warnThresholdSeconds)
            {
                state.Warned = true;
                PlayerAfkWarning?.Invoke(clientId);
            }
            if (!state.FlaggedAfk && state.IdleSeconds >= afkThresholdSeconds)
            {
                state.FlaggedAfk = true;
                PlayerFlaggedAfk?.Invoke(clientId);
            }
        }

        public void RemoveClient(ulong clientId)
        {
            tracked.Remove(clientId);
        }
    }
}
