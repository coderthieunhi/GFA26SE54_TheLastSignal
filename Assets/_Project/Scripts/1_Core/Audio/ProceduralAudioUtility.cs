using System.Collections.Generic;
using UnityEngine;
using TheLastSignal.Core.Bootstrap;

namespace TheLastSignal.Core.Audio
{
    /// <summary>
    /// Shared synthesis primitives, 2D/3D AudioSource configuration, and pooled pitch-safe
    /// one-shot playback for all procedural audio in The Last Signal.
    /// Guarantees click-free fade windows, seamless loop crossfades, integrated frequency sweeps,
    /// peak headroom normalization, and proper AudioListener settings from boot.
    /// </summary>
    public sealed class ProceduralAudioUtility : MonoBehaviour
    {
        public const int DefaultSampleRate = 44100;
        public const int CompactSampleRate = 22050;

        private const int UiPoolSize = 4;
        private const int WorldPoolSize = 8;

        private static ProceduralAudioUtility instance;

        private AudioSource[] uiPool;
        private int uiPoolIndex;
        private AudioSource[] worldPool;
        private int worldPoolIndex;
        private UnityEngine.Camera cachedMainCamera;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void BootstrapMasterAudioSettings()
        {
            float saved = PlayerPrefs.GetFloat("TLS_MasterVolume", 0.85f);
            AudioListener.volume = Mathf.Clamp01(saved);
            AudioListener.pause = false;
        }

        private static ProceduralAudioUtility EnsureHost()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return null;
            if (instance != null) return instance;

            GameObject go = new GameObject("AudioOneShotPool");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<ProceduralAudioUtility>();
            instance.InitializePools();
            return instance;
        }

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }
            instance = this;
            if (uiPool == null) InitializePools();
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        private void InitializePools()
        {
            uiPool = new AudioSource[UiPoolSize];
            for (int i = 0; i < UiPoolSize; i++)
            {
                GameObject child = new GameObject($"UI_Voice_{i}");
                child.transform.SetParent(transform, false);
                AudioSource src = child.AddComponent<AudioSource>();
                ConfigureUiSource(src, ignoreListenerPause: true);
                uiPool[i] = src;
            }

            worldPool = new AudioSource[WorldPoolSize];
            for (int i = 0; i < WorldPoolSize; i++)
            {
                GameObject child = new GameObject($"World_Voice_{i}");
                child.transform.SetParent(transform, false);
                AudioSource src = child.AddComponent<AudioSource>();
                Configure3DSource(src, 2.0f, 18.0f);
                worldPool[i] = src;
            }
        }

        /// <summary>
        /// Configures an AudioSource for crisp 2D playback that respects AudioListener.pause.
        /// </summary>
        public static void Configure2DSource(AudioSource src, bool ignoreListenerPause = false)
        {
            if (src == null) return;
            src.playOnAwake = false;
            src.spatialBlend = 0f;
            src.dopplerLevel = 0f;
            src.ignoreListenerPause = ignoreListenerPause;
        }

        /// <summary>
        /// Configures an AudioSource for menu / pause UI playback (keeps working while Solo game is paused).
        /// </summary>
        public static void ConfigureUiSource(AudioSource src, bool ignoreListenerPause = true)
        {
            Configure2DSource(src, ignoreListenerPause);
        }

        /// <summary>
        /// Configures an AudioSource for strict 3D planar attenuation in a 2D top-down world.
        /// Eliminates map-wide 2D leaks and pitch-warping Doppler artifacts.
        /// </summary>
        public static void Configure3DSource(AudioSource src, float minDistance = 1.8f, float maxDistance = 18f)
        {
            if (src == null) return;
            src.playOnAwake = false;
            src.spatialBlend = 1.0f;
            src.rolloffMode = AudioRolloffMode.Linear;
            src.minDistance = Mathf.Max(0.5f, minDistance);
            src.maxDistance = Mathf.Max(src.minDistance + 1f, maxDistance);
            src.dopplerLevel = 0f;
            src.ignoreListenerPause = false;
        }

        /// <summary>
        /// Plays a 2D UI sound using a pooled voice so pitch never mutates shared AudioSources
        /// and tails survive panel deactivation (e.g. closing modals).
        /// </summary>
        public static void PlayUiOneShot(AudioClip clip, float volume = 0.5f, float pitch = 1f)
        {
            if (clip == null) return;
            ProceduralAudioUtility host = EnsureHost();
            if (host == null || host.uiPool == null) return;

            AudioSource src = host.uiPool[host.uiPoolIndex];
            host.uiPoolIndex = (host.uiPoolIndex + 1) % host.uiPool.Length;
            src.Stop();
            src.pitch = Mathf.Clamp(pitch, 0.5f, 2f);
            src.clip = clip;
            src.volume = Mathf.Clamp01(volume);
            src.Play();
        }

        /// <summary>
        /// Plays a 3D spatialized sound at worldXY (z = 0) with independent pitch and proper Linear rolloff.
        /// </summary>
        public static void PlayWorldOneShot(AudioClip clip, Vector3 worldPos, float volume = 0.6f, float pitch = 1f, float minDistance = 2f, float maxDistance = 18f)
        {
            if (clip == null || AudioListener.pause) return;
            ProceduralAudioUtility host = EnsureHost();
            if (host == null || host.worldPool == null) return;

            AudioSource src = host.worldPool[host.worldPoolIndex];
            host.worldPoolIndex = (host.worldPoolIndex + 1) % host.worldPool.Length;
            src.Stop();
            if (host.cachedMainCamera == null || !host.cachedMainCamera.isActiveAndEnabled)
            {
                host.cachedMainCamera = Camera.main;
            }
            float listenerZ = host.cachedMainCamera != null ? host.cachedMainCamera.transform.position.z : -10f;
            src.transform.position = new Vector3(worldPos.x, worldPos.y, listenerZ);
            src.minDistance = Mathf.Max(0.5f, minDistance);
            src.maxDistance = Mathf.Max(src.minDistance + 1f, maxDistance);
            src.pitch = Mathf.Clamp(pitch, 0.5f, 2f);
            src.clip = clip;
            src.volume = Mathf.Clamp01(volume);
            src.Play();
        }

        /// <summary>
        /// Stops any currently ringing pooled world sounds (used on match end / pause reset).
        /// </summary>
        public static void StopAllWorldOneShots()
        {
            if (instance == null || instance.worldPool == null) return;
            for (int i = 0; i < instance.worldPool.Length; i++)
            {
                if (instance.worldPool[i] != null && instance.worldPool[i].isPlaying)
                {
                    instance.worldPool[i].Stop();
                }
            }
        }

        /// <summary>
        /// Band-limited odd-harmonic approximation of a square wave (harmonics 1, 3, 5).
        /// Avoids sample-0 DC jump and 22kHz aliasing screech while preserving sci-fi synth bite.
        /// </summary>
        public static float SoftSquare(float phaseRadians)
        {
            return 0.72f * (Mathf.Sin(phaseRadians)
                          + Mathf.Sin(3f * phaseRadians) * 0.333f
                          + Mathf.Sin(5f * phaseRadians) * 0.18f);
        }

        /// <summary>
        /// Raised-cosine attack and release taper to eliminate start/end zero-crossing pops.
        /// </summary>
        public static void ApplyFadeWindow(float[] samples, int sampleRate, float fadeInSec = 0.004f, float fadeOutSec = 0.008f)
        {
            if (samples == null || samples.Length < 4 || sampleRate <= 0) return;

            int len = samples.Length;
            int inCount = Mathf.Min(len / 2, Mathf.Max(2, Mathf.RoundToInt(fadeInSec * sampleRate)));
            int outCount = Mathf.Min(len / 2, Mathf.Max(2, Mathf.RoundToInt(fadeOutSec * sampleRate)));

            for (int i = 0; i < inCount; i++)
            {
                float u = (float)i / inCount;
                float gain = 0.5f * (1f - Mathf.Cos(u * Mathf.PI));
                samples[i] *= gain;
            }

            for (int i = 0; i < outCount; i++)
            {
                float u = (float)i / outCount;
                float gain = 0.5f * (1f + Mathf.Cos(u * Mathf.PI));
                int idx = len - outCount + i;
                samples[idx] *= gain;
            }

            samples[0] = 0f;
            samples[len - 1] = 0f;
        }

        /// <summary>
        /// Smoothly joins the end and start of a looping buffer at a C1-continuous common midpoint so looping produces zero seam clicks.
        /// </summary>
        public static void CrossfadeLoopSeams(float[] samples, int crossfadeSamples = 1024)
        {
            if (samples == null || samples.Length < 16) return;
            int fade = Mathf.Clamp(crossfadeSamples, 8, samples.Length / 4);
            int len = samples.Length;
            float seamMidpoint = 0.5f * (samples[0] + samples[len - 1]);

            for (int i = 0; i < fade; i++)
            {
                float u = (float)i / Mathf.Max(1, fade - 1);
                float weight = 0.5f * (1f - Mathf.Cos(u * Mathf.PI)); // 0 at seam -> 1 interior
                samples[i] = Mathf.Lerp(seamMidpoint, samples[i], weight);
                int tailIdx = len - 1 - i;
                samples[tailIdx] = Mathf.Lerp(seamMidpoint, samples[tailIdx], weight);
            }
        }

        /// <summary>
        /// Scales buffer uniformly if any peak exceeds maxPeak, guaranteeing zero hard clipping.
        /// </summary>
        public static void NormalizePeak(float[] samples, float maxPeak = 0.85f)
        {
            if (samples == null || samples.Length == 0 || maxPeak <= 0f) return;
            float peak = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float abs = Mathf.Abs(samples[i]);
                if (abs > peak) peak = abs;
            }
            if (peak > maxPeak && peak > 0.0001f)
            {
                float scale = maxPeak / peak;
                for (int i = 0; i < samples.Length; i++)
                {
                    samples[i] *= scale;
                }
            }
        }

        /// <summary>
        /// Applies a short raised-cosine edge taper to streamed PCM voice chunks to hide packet/gating boundaries.
        /// </summary>
        public static void ApplyChunkEdgeTaper(float[] samples, int fadeSamples = 40)
        {
            if (samples == null || samples.Length < 8) return;
            int fade = Mathf.Min(fadeSamples, samples.Length / 4);
            for (int i = 0; i < fade; i++)
            {
                float u = (float)i / fade;
                float w = 0.5f * (1f - Mathf.Cos(u * Mathf.PI));
                samples[i] *= w;
                samples[samples.Length - 1 - i] *= w;
            }
        }

        /// <summary>
        /// Deterministic pseudo-random helper in [-1, 1] so synthesized clips sound identical across runs without polluting UnityEngine.Random.
        /// </summary>
        public static float HashNoise(int index, uint seed = 1337u)
        {
            uint x = (uint)index * 747796405u + seed * 2891336453u;
            x = ((x >> ((int)((x >> 28) + 4))) ^ x) * 277803737u;
            x = (x >> 22) ^ x;
            return (x / (float)uint.MaxValue) * 2f - 1f;
        }

        public static AudioClip BuildClip(string name, float[] samples, int sampleRate = DefaultSampleRate, float fadeInSec = 0.004f, float fadeOutSec = 0.008f, float maxPeak = 0.85f)
        {
            ApplyFadeWindow(samples, sampleRate, fadeInSec, fadeOutSec);
            NormalizePeak(samples, maxPeak);
            AudioClip clip = AudioClip.Create(name, samples.Length, 1, sampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }
    }
}
