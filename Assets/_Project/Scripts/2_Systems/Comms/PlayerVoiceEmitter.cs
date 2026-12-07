using System;
using UnityEngine;

namespace TheLastSignal.Systems.Comms
{
    /// <summary>
    /// Audio receiver and playback component for voice chat.
    /// Streams incoming voice chunks smoothly through a dedicated 4-slot AudioSource ring
    /// on child GameObjects with walkie-talkie band-pass filters (450Hz-3400Hz), avoiding
    /// per-chunk AudioClip allocations/leaks and self-interruption on a single AudioSource.
    /// </summary>
    public class PlayerVoiceEmitter : MonoBehaviour
    {
        private const int StreamSlotCount = 4;

        private AudioSource[] voiceStreamSources;
        private AudioClip[] voiceClipPool;
        private int nextStreamIndex = 0;

        private AudioSource radioEffectsAudioSource;

        private double nextPlayDspTime = 0.0;
        private float lastChunkReceivedTime = 0f;
        private bool isSpeaking = false;
        private float currentVoiceLevel = 0f;

        private const float SilenceTimeoutSeconds = 0.48f;

        public bool IsSpeaking => isSpeaking;
        public float CurrentVoiceLevel => currentVoiceLevel;

        public event Action<bool, float> OnSpeakingStateChanged;

        private static bool IsDedicatedHeadless =>
            SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null ||
            TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer;

        private void Awake()
        {
            if (IsDedicatedHeadless)
            {
                enabled = false;
                return;
            }
            EnsureAudioComponents();
        }

        private void OnDisable()
        {
            StopVoice();
        }

        private void OnDestroy()
        {
            if (voiceClipPool != null)
            {
                for (int i = 0; i < voiceClipPool.Length; i++)
                {
                    if (voiceClipPool[i] != null)
                    {
                        Destroy(voiceClipPool[i]);
                        voiceClipPool[i] = null;
                    }
                }
            }
        }

        private void EnsureAudioComponents()
        {
            if (voiceStreamSources != null && voiceStreamSources.Length == StreamSlotCount && voiceStreamSources[0] != null)
            {
                return;
            }

            // Disable any legacy filters left directly on the root Player object so non-radio SFX aren't muffled
            var rootHp = GetComponent<AudioHighPassFilter>();
            if (rootHp != null) rootHp.enabled = false;
            var rootLp = GetComponent<AudioLowPassFilter>();
            if (rootLp != null) rootLp.enabled = false;

            voiceStreamSources = new AudioSource[StreamSlotCount];
            voiceClipPool = new AudioClip[StreamSlotCount];

            for (int i = 0; i < StreamSlotCount; i++)
            {
                string childName = $"VoiceStreamSlot_{i}";
                Transform existing = transform.Find(childName);
                GameObject slotGo = existing != null ? existing.gameObject : new GameObject(childName);
                if (existing == null)
                {
                    slotGo.transform.SetParent(transform, false);
                }

                AudioSource src = slotGo.GetComponent<AudioSource>();
                if (src == null) src = slotGo.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.loop = false;
                src.spatialBlend = 0.30f; // Subtle 2D/3D tactical radio positioning
                src.rolloffMode = AudioRolloffMode.Linear;
                src.minDistance = 2f;
                src.maxDistance = 25f;
                src.dopplerLevel = 0f;

                AudioHighPassFilter hp = slotGo.GetComponent<AudioHighPassFilter>();
                if (hp == null) hp = slotGo.AddComponent<AudioHighPassFilter>();
                hp.cutoffFrequency = 450f;

                AudioLowPassFilter lp = slotGo.GetComponent<AudioLowPassFilter>();
                if (lp == null) lp = slotGo.AddComponent<AudioLowPassFilter>();
                lp.cutoffFrequency = 3400f;

                voiceStreamSources[i] = src;
            }

            // Dedicated AudioSource for squelch radio chirps matching voice rolloff & radio filter
            Transform fxChild = transform.Find("RadioEffectsSource");
            GameObject fxGo = fxChild != null ? fxChild.gameObject : new GameObject("RadioEffectsSource");
            if (fxChild == null) fxGo.transform.SetParent(transform, false);

            radioEffectsAudioSource = fxGo.GetComponent<AudioSource>();
            if (radioEffectsAudioSource == null) radioEffectsAudioSource = fxGo.AddComponent<AudioSource>();
            radioEffectsAudioSource.playOnAwake = false;
            radioEffectsAudioSource.spatialBlend = 0.30f;
            radioEffectsAudioSource.rolloffMode = AudioRolloffMode.Linear;
            radioEffectsAudioSource.minDistance = 2f;
            radioEffectsAudioSource.maxDistance = 25f;
            radioEffectsAudioSource.dopplerLevel = 0f;
        }

        private void Update()
        {
            if (isSpeaking && Time.time - lastChunkReceivedTime > SilenceTimeoutSeconds)
            {
                isSpeaking = false;
                currentVoiceLevel = 0f;
                OnSpeakingStateChanged?.Invoke(false, 0f);

                // Play channel closing squelch burst at restrained level
                if (radioEffectsAudioSource != null)
                {
                    radioEffectsAudioSource.PlayOneShot(VoiceAudioSynthesizer.GetRadioChirpOffClip(), 0.32f);
                }
            }
        }

        /// <summary>
        /// Enqueues and plays a voice chunk from the network without clip leaks or clipping prior chunks.
        /// </summary>
        public void PlayVoiceChunk(float[] samples, int sampleRate)
        {
            if (IsDedicatedHeadless) return;
            if (samples == null || samples.Length == 0) return;
            if (sampleRate < 8000 || sampleRate > 48000) return;

            EnsureAudioComponents();

            // First chunk in a new transmission: play radio opening squelch chirp
            if (!isSpeaking)
            {
                isSpeaking = true;
                if (radioEffectsAudioSource != null)
                {
                    radioEffectsAudioSource.PlayOneShot(VoiceAudioSynthesizer.GetRadioChirpOnClip(), 0.30f);
                }
                // Small jitter buffer of 40ms to avoid underrun
                nextPlayDspTime = AudioSettings.dspTime + 0.040;
            }

            lastChunkReceivedTime = Time.time;
            currentVoiceLevel = VoiceAudioSynthesizer.CalculateRms(samples, samples.Length);
            OnSpeakingStateChanged?.Invoke(true, currentVoiceLevel);

            TheLastSignal.Core.Audio.ProceduralAudioUtility.ApplyChunkEdgeTaper(samples, Mathf.Min(48, samples.Length / 4));

            int slot = nextStreamIndex;
            nextStreamIndex = (nextStreamIndex + 1) % StreamSlotCount;

            AudioSource src = voiceStreamSources[slot];
            src.Stop();
            src.clip = null;

            AudioClip reusable = voiceClipPool[slot];
            if (reusable == null || reusable.samples != samples.Length || reusable.frequency != sampleRate)
            {
                if (reusable != null)
                {
                    Destroy(reusable);
                }
                reusable = AudioClip.Create($"VoiceStreamChunk_{slot}", samples.Length, 1, sampleRate, false);
                voiceClipPool[slot] = reusable;
            }
            reusable.SetData(samples, 0);

            double currentDsp = AudioSettings.dspTime;
            if (nextPlayDspTime < currentDsp)
            {
                nextPlayDspTime = currentDsp + 0.010;
            }

            src.clip = reusable;
            src.PlayScheduled(nextPlayDspTime);

            double chunkDuration = (double)samples.Length / sampleRate;
            nextPlayDspTime += chunkDuration;
        }

        /// <summary>
        /// Immediately silences voice playback (e.g. on player death or disconnect).
        /// </summary>
        public void StopVoice()
        {
            if (voiceStreamSources != null)
            {
                for (int i = 0; i < voiceStreamSources.Length; i++)
                {
                    if (voiceStreamSources[i] != null && voiceStreamSources[i].isPlaying)
                    {
                        voiceStreamSources[i].Stop();
                    }
                }
            }

            if (isSpeaking)
            {
                isSpeaking = false;
                currentVoiceLevel = 0f;
                OnSpeakingStateChanged?.Invoke(false, 0f);
            }
        }
    }
}
