using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace TheLastSignal.Systems.Comms
{
    /// <summary>
    /// Local microphone capture system for Push-to-Talk voice chat.
    /// Captures ~60ms audio chunks at 16000Hz, quantizes them to 16-bit PCM,
    /// and fires callbacks for network transmission.
    /// </summary>
    public class VoiceRecorder : IDisposable
    {
        public const int SampleRate = 8000;
        public const int ChunkSize = 400; // 50ms chunks at 8kHz (800 bytes PCM16, fits safely inside single UTP MTU)
        private const float NoiseGateThreshold = 0.008f;

        private string selectedDevice = null;
        private AudioClip recordingClip = null;
        private int lastSamplePosition = 0;
        private bool isInitialized = false;
        private bool isPushToTalkActive = false;
        private float currentVoiceLevel = 0f;

        private readonly float[] sampleBuffer = new float[SampleRate]; // Up to 1s capacity to survive frame hitches
        private readonly float[] chunkScratch = new float[ChunkSize];
        private float[] readScratch = new float[ChunkSize * 4];
        private float[] wrapScratch = new float[ChunkSize * 2];
        private int bufferedSampleCount = 0;

        public bool IsHardwareAvailable => isInitialized;
        public bool IsPushToTalkActive => isPushToTalkActive;
        public float CurrentVoiceLevel => currentVoiceLevel;

        /// <summary>
        /// Fired when an audio chunk is ready to transmit.
        /// (pcmData, sampleCount, sampleRate, rmsLevel)
        /// </summary>
        public event Action<byte[], int, int, float> OnVoiceChunkReady;

        public VoiceRecorder()
        {
            CheckHardwareAvailability();
        }

        private void CheckHardwareAvailability()
        {
            if (Microphone.devices == null || Microphone.devices.Length == 0)
            {
                Debug.LogWarning("<color=orange>[VoiceRecorder]</color> No microphone hardware detected. Push-to-talk voice input will be inactive.");
                isInitialized = false;
                return;
            }

            selectedDevice = Microphone.devices[0];
            isInitialized = true;
        }

        private bool EnsureCaptureStarted()
        {
            if (!isInitialized || string.IsNullOrEmpty(selectedDevice)) return false;
            if (recordingClip != null && Microphone.IsRecording(selectedDevice)) return true;

            recordingClip = Microphone.Start(selectedDevice, true, 1, SampleRate);
            lastSamplePosition = Microphone.GetPosition(selectedDevice);
            return recordingClip != null;
        }

        /// <summary>
        /// Reads input and captures microphone audio. Should be called each frame in Update().
        /// </summary>
        /// <param name="allowTransmit">Set to false if player is The Shade or comms are blocked.</param>
        public void Update(bool allowTransmit)
        {
            if (!isInitialized) return;

            // 1. Read Push-to-Talk input (V Key)
            bool pttPressed = Keyboard.current != null && Keyboard.current.vKey.isPressed;

            isPushToTalkActive = pttPressed && allowTransmit;
            if (!isPushToTalkActive && recordingClip == null)
            {
                bufferedSampleCount = 0;
                currentVoiceLevel = 0f;
                return;
            }

            if (isPushToTalkActive && !EnsureCaptureStarted())
            {
                isPushToTalkActive = false;
                return;
            }

            if (recordingClip == null) return;

            int currentSamplePos = Microphone.GetPosition(selectedDevice);
            if (currentSamplePos < 0) return;

            int samplesAvailable = currentSamplePos - lastSamplePosition;
            if (samplesAvailable < 0)
            {
                // Circular wrap-around past 1-second mark
                samplesAvailable += SampleRate;
            }

            if (samplesAvailable <= 0) return;

            // If PTT is NOT active or transmission is forbidden (The Shade), discard audio to avoid latency lag
            if (!isPushToTalkActive)
            {
                lastSamplePosition = currentSamplePos;
                bufferedSampleCount = 0;
                currentVoiceLevel = 0f;
                return;
            }

            // Read available samples from circular clip without per-frame GC spikes
            if (readScratch.Length < samplesAvailable) readScratch = new float[samplesAvailable];
            if (lastSamplePosition + samplesAvailable <= SampleRate)
            {
                if (readScratch.Length == samplesAvailable)
                {
                    recordingClip.GetData(readScratch, lastSamplePosition);
                }
                else
                {
                    if (wrapScratch.Length < samplesAvailable) wrapScratch = new float[samplesAvailable];
                    recordingClip.GetData(wrapScratch, lastSamplePosition);
                    Array.Copy(wrapScratch, 0, readScratch, 0, samplesAvailable);
                }
            }
            else
            {
                // Wrap-around read
                int part1 = SampleRate - lastSamplePosition;
                int part2 = samplesAvailable - part1;
                if (wrapScratch.Length < part1) wrapScratch = new float[part1];
                recordingClip.GetData(wrapScratch, lastSamplePosition);
                Array.Copy(wrapScratch, 0, readScratch, 0, part1);

                if (part2 > 0)
                {
                    if (wrapScratch.Length < part2) wrapScratch = new float[part2];
                    recordingClip.GetData(wrapScratch, 0);
                    Array.Copy(wrapScratch, 0, readScratch, part1, part2);
                }
            }

            lastSamplePosition = currentSamplePos;

            // Append to accumulator buffer
            if (samplesAvailable > 0)
            {
                int copyCount = Math.Min(samplesAvailable, sampleBuffer.Length - bufferedSampleCount);
                if (copyCount > 0)
                {
                    Array.Copy(readScratch, 0, sampleBuffer, bufferedSampleCount, copyCount);
                    bufferedSampleCount += copyCount;
                }
            }

            // Dispatch full chunks of ChunkSize (60ms)
            while (bufferedSampleCount >= ChunkSize)
            {
                Array.Copy(sampleBuffer, 0, chunkScratch, 0, ChunkSize);

                // Shift remaining samples down cleanly
                bufferedSampleCount -= ChunkSize;
                if (bufferedSampleCount > 0)
                {
                    Array.Copy(sampleBuffer, ChunkSize, sampleBuffer, 0, bufferedSampleCount);
                }

                float rms = VoiceAudioSynthesizer.CalculateRms(chunkScratch, ChunkSize);
                currentVoiceLevel = rms;

                // Send chunk if above noise gate
                if (rms >= NoiseGateThreshold)
                {
                    byte[] pcmData = VoiceAudioSynthesizer.FloatToPcm16(chunkScratch, ChunkSize);
                    OnVoiceChunkReady?.Invoke(pcmData, ChunkSize, SampleRate, rms);
                }
            }
        }

        public void Dispose()
        {
            if (!string.IsNullOrEmpty(selectedDevice) && Microphone.IsRecording(selectedDevice))
            {
                Microphone.End(selectedDevice);
            }
            recordingClip = null;
            isInitialized = false;
        }
    }
}
