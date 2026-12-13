using UnityEngine;

namespace TheLastSignal.Core.Bootstrap
{
    /// <summary>
    /// Tracks rolling frame time and server tick FPS with zero per-frame heap allocations.
    /// Reported periodically in DedicatedServer heartbeats for Admin observability.
    /// </summary>
    public class ServerPerformanceTracker
    {
        private float accumulatedSeconds;
        private int accumulatedFrames;
        private float lastAverageFps = 60f;
        private float lastAvgFrameTimeMs = 16.67f;

        public float AverageFps => lastAverageFps;
        public float AvgFrameTimeMs => lastAvgFrameTimeMs;

        public void Sample(float unscaledDeltaTime)
        {
            if (unscaledDeltaTime <= 0f || unscaledDeltaTime > 2f)
            {
                return;
            }

            accumulatedSeconds += unscaledDeltaTime;
            accumulatedFrames++;

            if (accumulatedSeconds >= 1f && accumulatedFrames > 0)
            {
                lastAverageFps = accumulatedFrames / accumulatedSeconds;
                lastAvgFrameTimeMs = (accumulatedSeconds * 1000f) / accumulatedFrames;
                accumulatedSeconds = 0f;
                accumulatedFrames = 0;
            }
        }
    }
}
