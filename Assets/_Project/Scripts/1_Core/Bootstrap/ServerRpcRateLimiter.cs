using System.Collections.Generic;

namespace TheLastSignal.Core.Bootstrap
{
    /// <summary>
    /// Shared per-client ServerRpc cooldown / anti-spam guard for Dedicated Server & Host validation.
    /// Rejects floods of interaction/chat/ping/noise RPCs above allowed frequency.
    /// </summary>
    public class ServerRpcRateLimiter
    {
        private readonly Dictionary<ulong, float> lastAllowedTimes = new Dictionary<ulong, float>();
        private readonly float minIntervalSeconds;

        public ServerRpcRateLimiter(float minIntervalSeconds)
        {
            this.minIntervalSeconds = minIntervalSeconds > 0f ? minIntervalSeconds : 0.1f;
        }

        public bool TryConsume(ulong clientId, float nowUnscaledTime)
        {
            if (lastAllowedTimes.TryGetValue(clientId, out float lastTime))
            {
                if (nowUnscaledTime - lastTime < minIntervalSeconds)
                {
                    return false;
                }
            }
            lastAllowedTimes[clientId] = nowUnscaledTime;
            return true;
        }

        public void RemoveClient(ulong clientId)
        {
            lastAllowedTimes.Remove(clientId);
        }

        public void Clear()
        {
            lastAllowedTimes.Clear();
        }
    }
}
