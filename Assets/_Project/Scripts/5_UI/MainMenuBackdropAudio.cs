using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Handles Main Menu atmosphere & persisted preferences:
    /// - Procedural deep-space hull drone & 142.8 MHz beacon ambient loop (no external audio required).
    /// - Mechanical hover/click SFX attached cleanly to menu buttons.
    /// - Subtle mouse parallax + emergency beacon pulse + CRT scanline overlay animation.
    /// - Master Volume & Fullscreen settings persisted via PlayerPrefs.
    /// </summary>
    public class MainMenuBackdropAudio : MonoBehaviour
    {
        public const string VolumePrefKey = "TLS_MasterVolume";
        public const string UnmutedVolumePrefKey = "TLS_UnmutedVolume";
        public const string FullscreenPrefKey = "TLS_Fullscreen";

        public enum MenuSfxKind
        {
            Standard,
            ConfirmHeavy,
            AlertCancel
        }

        private AudioSource ambientSource;
        private AudioSource sfxSource;
        private AudioClip ambientClip;
        private AudioClip hoverClip;
        private AudioClip clickClip;
        private AudioClip confirmHeavyClip;
        private AudioClip alertCancelClip;
        private float suppressSelectSfxUntil;

        private RectTransform keyArtRect;
        private Graphic signalPulseGraphic;
        private Graphic titleFlickerGraphic;
        private Image corridorGlowGraphic;
        private RectTransform[] fogRects;
        private Image[] fogImages;
        private Vector2[] fogBaseAnchors;
        private Image wallLightFlickerImg;
        private Image sparkFlickerImg;
        private Image[] hudPulseDots;
        private RectTransform[] moteRects;
        private Image[] moteImages;
        private float[] moteBaseAlpha;
        private float[] moteSpeeds;
        private float[] moteDriftX;
        private float[] motePhases;
        private Vector2 currentParallaxOffset;
        private float baseArtScale = 1.06f;

        public float SavedVolume => Mathf.Clamp01(PlayerPrefs.GetFloat(VolumePrefKey, 0.85f));
        public bool IsMuted => SavedVolume <= 0.005f;
        public bool SavedFullscreen => PlayerPrefs.GetInt(FullscreenPrefKey, Screen.fullScreen ? 1 : 0) == 1;

        public void Initialize(RectTransform backdropArtRect, Graphic pulseGraphic, Graphic titleAfterimageGraphic = null, Image[] hudDots = null)
        {
            keyArtRect = backdropArtRect;
            signalPulseGraphic = pulseGraphic;
            titleFlickerGraphic = titleAfterimageGraphic;
            if (hudDots != null) hudPulseDots = hudDots;
            if (keyArtRect != null)
            {
                keyArtRect.localScale = new Vector3(baseArtScale, baseArtScale, 1f);
            }

            EnsureAudioSources();
            LoadAndApplySettings();
        }

        public void RegisterAtmosphereParticles(RectTransform[] motes, Image[] images, float[] baseAlphas, float[] speeds, float[] driftX, float[] phases, Image corridorGlow)
        {
            moteRects = motes;
            moteImages = images;
            moteBaseAlpha = baseAlphas;
            moteSpeeds = speeds;
            moteDriftX = driftX;
            motePhases = phases;
            corridorGlowGraphic = corridorGlow;
        }

        public void RegisterEnvironmentMotion(
            RectTransform[] fogs,
            Image[] fogImgs,
            Image wallFlicker,
            Image sparkFlicker,
            Image[] hudDots)
        {
            fogRects = fogs;
            fogImages = fogImgs;
            if (fogs != null)
            {
                fogBaseAnchors = new Vector2[fogs.Length];
                for (int i = 0; i < fogs.Length; i++)
                {
                    fogBaseAnchors[i] = fogs[i] != null ? fogs[i].anchoredPosition : Vector2.zero;
                }
            }
            wallLightFlickerImg = wallFlicker;
            sparkFlickerImg = sparkFlicker;
            hudPulseDots = hudDots;
        }

        public void LoadAndApplySettings()
        {
            float vol = SavedVolume;
            AudioListener.volume = vol;

#if !UNITY_EDITOR
            Screen.fullScreen = SavedFullscreen;
#endif
        }

        public void SetMasterVolume(float volume)
        {
            float clamped = Mathf.Clamp01(volume);
            if (clamped > 0.01f)
            {
                PlayerPrefs.SetFloat(UnmutedVolumePrefKey, clamped);
            }
            PlayerPrefs.SetFloat(VolumePrefKey, clamped);
            PlayerPrefs.Save();
            AudioListener.volume = clamped;
        }

        public bool ToggleMute()
        {
            if (IsMuted)
            {
                float restore = Mathf.Clamp(PlayerPrefs.GetFloat(UnmutedVolumePrefKey, 0.85f), 0.1f, 1f);
                SetMasterVolume(restore);
                return false;
            }
            else
            {
                float prev = Mathf.Clamp(SavedVolume, 0.1f, 1f);
                PlayerPrefs.SetFloat(UnmutedVolumePrefKey, prev);
                PlayerPrefs.SetFloat(VolumePrefKey, 0f);
                PlayerPrefs.Save();
                AudioListener.volume = 0f;
                return true;
            }
        }

        public void SetFullscreen(bool isFullscreen)
        {
            PlayerPrefs.SetInt(FullscreenPrefKey, isFullscreen ? 1 : 0);
            PlayerPrefs.Save();
            Screen.fullScreen = isFullscreen;
        }

        public void SetAmbienceActive(bool active)
        {
            EnsureAudioSources();
            if (ambientSource == null) return;

            if (active)
            {
                if (!ambientSource.isPlaying && ambientClip != null)
                {
                    ambientSource.clip = ambientClip;
                    ambientSource.Play();
                }
            }
            else if (ambientSource.isPlaying)
            {
                ambientSource.Stop();
            }
        }

        public void SuppressSelectSfxForSeconds(float duration)
        {
            suppressSelectSfxUntil = Time.unscaledTime + duration;
        }

        public void PlayHover()
        {
            EnsureAudioSources();
            if (sfxSource != null && hoverClip != null)
            {
                sfxSource.PlayOneShot(hoverClip, 0.35f);
            }
        }

        public void PlayClick() => PlayClick(MenuSfxKind.Standard);

        public void PlayClick(MenuSfxKind kind)
        {
            EnsureAudioSources();
            if (sfxSource == null) return;

            AudioClip clip = kind switch
            {
                MenuSfxKind.ConfirmHeavy => confirmHeavyClip != null ? confirmHeavyClip : clickClip,
                MenuSfxKind.AlertCancel => alertCancelClip != null ? alertCancelClip : clickClip,
                _ => clickClip
            };
            float vol = kind == MenuSfxKind.ConfirmHeavy ? 0.65f : 0.52f;
            if (clip != null)
            {
                sfxSource.PlayOneShot(clip, vol);
            }
        }

        public void AttachButtonSfx(Button btn, bool includeSelectSfx = false, MenuSfxKind clickKind = MenuSfxKind.Standard)
        {
            if (btn == null) return;

            btn.onClick.AddListener(() => PlayClick(clickKind));

            EventTrigger trigger = btn.GetComponent<EventTrigger>();
            if (trigger == null) trigger = btn.gameObject.AddComponent<EventTrigger>();

            EventTrigger.Entry enterEntry = new EventTrigger.Entry
            {
                eventID = EventTriggerType.PointerEnter
            };
            enterEntry.callback.AddListener(_ =>
            {
                if (btn.interactable) PlayHover();
            });
            trigger.triggers.Add(enterEntry);

            if (includeSelectSfx)
            {
                EventTrigger.Entry selectEntry = new EventTrigger.Entry
                {
                    eventID = EventTriggerType.Select
                };
                selectEntry.callback.AddListener(_ =>
                {
                    if (btn.interactable && Time.unscaledTime > suppressSelectSfxUntil)
                    {
                        PlayHover();
                    }
                });
                trigger.triggers.Add(selectEntry);
            }
        }

        private void Update()
        {
            if (keyArtRect != null && Screen.width > 0 && Screen.height > 0)
            {
                Vector2 mousePos = UnityEngine.InputSystem.Mouse.current != null
                    ? UnityEngine.InputSystem.Mouse.current.position.ReadValue()
                    : new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);

                float nx = Mathf.Clamp((mousePos.x / Screen.width) - 0.5f, -0.5f, 0.5f);
                float ny = Mathf.Clamp((mousePos.y / Screen.height) - 0.5f, -0.5f, 0.5f);

                Vector2 targetOffset = new Vector2(-nx * 28f, -ny * 16f);
                currentParallaxOffset = Vector2.Lerp(currentParallaxOffset, targetOffset, Time.unscaledDeltaTime * 4.5f);
                keyArtRect.anchoredPosition = currentParallaxOffset;
            }

            float now = Time.unscaledTime;

            if (signalPulseGraphic != null)
            {
                // Failing emergency beacon: heartbeat swell + subtle erratic power dips
                float swell = 0.42f + 0.58f * (0.5f + 0.5f * Mathf.Sin(now * 2.3f));
                float noise = Mathf.PerlinNoise(now * 8.5f, 1.37f);
                float brownout = noise < 0.23f ? 0.28f : (noise > 0.86f ? 1.08f : 1.0f);
                Color c = signalPulseGraphic.color;
                c.a = Mathf.Clamp01(swell * brownout);
                signalPulseGraphic.color = c;
            }

            if (titleFlickerGraphic != null)
            {
                // Very subtle chromatic afterimage breathing so main title stays razor-sharp
                float gate = Mathf.PerlinNoise(now * 1.4f, 4.12f);
                float micro = Mathf.PerlinNoise(now * 14.0f, 9.41f);
                float alpha = gate > 0.72f
                    ? Mathf.Lerp(0.14f, 0.30f, micro)
                    : 0.18f + 0.04f * Mathf.Sin(now * 1.3f);
                Color tc = titleFlickerGraphic.color;
                tc.a = alpha;
                titleFlickerGraphic.color = tc;
            }

            if (corridorGlowGraphic != null)
            {
                // Restrained deep emergency depth (keeps The Shade clearly legible against fog)
                float breath = 0.024f + 0.032f * (0.5f + 0.5f * Mathf.Sin(now * 1.05f));
                float dipNoise = Mathf.PerlinNoise(now * 5.2f, 3.81f);
                float flicker = dipNoise < 0.14f ? 0.42f : 1.0f;
                Color gc = corridorGlowGraphic.color;
                gc.a = breath * flicker;
                corridorGlowGraphic.color = gc;
            }

            if (wallLightFlickerImg != null)
            {
                // Faint damaged ballast flicker on right-corridor wall light every few seconds
                float gate = Mathf.PerlinNoise(now * 1.6f, 11.4f);
                float stutter = Mathf.PerlinNoise(now * 24f, 2.1f);
                float alpha = gate > 0.72f ? Mathf.Lerp(0.01f, 0.065f, stutter) : 0.025f;
                Color wc = wallLightFlickerImg.color;
                wc.a = alpha;
                wallLightFlickerImg.color = wc;
            }

            if (sparkFlickerImg != null)
            {
                float sparkPulse = Mathf.PerlinNoise(now * 9.5f, 6.3f);
                Color spc = sparkFlickerImg.color;
                spc.a = sparkPulse > 0.62f ? Mathf.Lerp(0.04f, 0.18f, sparkPulse) : 0.02f;
                sparkFlickerImg.color = spc;
            }

            if (fogRects != null && fogBaseAnchors != null)
            {
                for (int i = 0; i < fogRects.Length; i++)
                {
                    RectTransform frt = fogRects[i];
                    if (frt == null) continue;
                    float dir = (i % 2 == 0) ? 1f : -1f;
                    float dx = Mathf.Sin(now * (0.14f + i * 0.04f) + i * 1.8f) * 34f * dir;
                    float dy = Mathf.Cos(now * 0.11f + i * 2.1f) * 8f;
                    frt.anchoredPosition = fogBaseAnchors[i] + new Vector2(dx, dy);

                    if (fogImages != null && i < fogImages.Length && fogImages[i] != null)
                    {
                        Color fc = fogImages[i].color;
                        fc.a = 0.038f + 0.022f * (0.5f + 0.5f * Mathf.Sin(now * 0.35f + i * 1.4f));
                        fogImages[i].color = fc;
                    }
                }
            }

            if (hudPulseDots != null)
            {
                for (int i = 0; i < hudPulseDots.Length; i++)
                {
                    if (hudPulseDots[i] == null) continue;
                    Color dc = hudPulseDots[i].color;
                    float rate = i == 0 ? 1.8f : 2.6f; // SEC & CORE telemetry heartbeat
                    dc.a = 0.42f + 0.48f * (0.5f + 0.5f * Mathf.Sin(now * rate + i * 1.5f));
                    hudPulseDots[i].color = dc;
                }
            }

            if (moteRects != null)
            {
                float dt = Time.unscaledDeltaTime;
                for (int i = 0; i < moteRects.Length; i++)
                {
                    RectTransform rt = moteRects[i];
                    if (rt == null) continue;

                    Vector2 aMin = rt.anchorMin;
                    aMin.y += moteSpeeds[i] * dt;
                    aMin.x += (moteDriftX[i] + Mathf.Sin(now * 0.9f + motePhases[i]) * 0.005f) * dt;

                    if (aMin.y > 0.96f)
                    {
                        aMin.y = 0.04f;
                    }
                    if (aMin.x > 0.98f) aMin.x = 0.44f;
                    else if (aMin.x < 0.42f) aMin.x = 0.96f;

                    rt.anchorMin = aMin;
                    rt.anchorMax = aMin;

                    if (moteImages != null && i < moteImages.Length && moteImages[i] != null)
                    {
                        Color mc = moteImages[i].color;
                        float fadeBand = Mathf.Sin(Mathf.InverseLerp(0.04f, 0.96f, aMin.y) * Mathf.PI);
                        float twinkle = 0.55f + 0.45f * Mathf.Sin(now * 2.2f + motePhases[i]);
                        mc.a = moteBaseAlpha[i] * fadeBand * twinkle;
                        moteImages[i].color = mc;
                    }
                }
            }
        }

        private void OnDisable()
        {
            if (ambientSource != null && ambientSource.isPlaying)
            {
                ambientSource.Stop();
            }
        }

        private void OnDestroy()
        {
            if (ambientClip != null) Destroy(ambientClip);
            if (hoverClip != null) Destroy(hoverClip);
            if (clickClip != null) Destroy(clickClip);
            if (confirmHeavyClip != null) Destroy(confirmHeavyClip);
            if (alertCancelClip != null) Destroy(alertCancelClip);
        }

        private void EnsureAudioSources()
        {
            if (ambientSource == null)
            {
                ambientSource = gameObject.AddComponent<AudioSource>();
                ambientSource.playOnAwake = false;
                ambientSource.loop = true;
                ambientSource.spatialBlend = 0f;
                ambientSource.volume = 0.24f;
            }

            if (sfxSource == null)
            {
                sfxSource = gameObject.AddComponent<AudioSource>();
                sfxSource.playOnAwake = false;
                sfxSource.loop = false;
                sfxSource.spatialBlend = 0f;
                sfxSource.volume = 0.7f;
            }

            if (ambientClip == null) ambientClip = CreateAmbientDroneClip();
            if (hoverClip == null) hoverClip = CreateTickClip("MenuHoverTick", 940f, 0.035f);
            if (clickClip == null) clickClip = CreateClickClip("MenuStandardClick");
            if (confirmHeavyClip == null) confirmHeavyClip = CreateHeavyConfirmClip("MenuConfirmHeavy");
            if (alertCancelClip == null) alertCancelClip = CreateAlertCancelClip("MenuAlertCancel");
        }

        private static AudioClip CreateHeavyConfirmClip(string name)
        {
            const int sampleRate = 22050;
            const float duration = 0.16f;
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                float latch = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(920f, 260f, Mathf.Clamp01(t * 48f)) * t) * Mathf.Exp(-t * 85f) * 0.42f;
                float sub = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(112f, 44f, Mathf.Clamp01(t * 14f)) * t) * Mathf.Exp(-t * 18f) * 0.56f;
                float grit = (Mathf.PerlinNoise(t * 620f, 3.3f) * 2f - 1f) * Mathf.Exp(-t * 65f) * 0.15f;
                data[i] = Mathf.Clamp((latch + sub + grit) * 0.85f, -0.9f, 0.9f);
            }
            AudioClip clip = AudioClip.Create(name, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip CreateAlertCancelClip(string name)
        {
            const int sampleRate = 22050;
            const float duration = 0.10f;
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                float tone = Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(540f, 210f, Mathf.Clamp01(t * 15f)) * t) * Mathf.Exp(-t * 36f) * 0.44f;
                float noise = (Mathf.PerlinNoise(t * 900f, 8.2f) * 2f - 1f) * Mathf.Exp(-t * 95f) * 0.16f;
                data[i] = Mathf.Clamp((tone + noise) * 0.8f, -0.9f, 0.9f);
            }
            AudioClip clip = AudioClip.Create(name, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip CreateAmbientDroneClip()
        {
            const int sampleRate = 22050;
            const float duration = 4.0f;
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                float phase = (float)i / samples;

                // Deep hull vibration (52Hz + 78Hz fifth), integer cycles across 4.0s for seamless loop
                float drone = Mathf.Sin(2f * Mathf.PI * 52f * t) * 0.42f
                            + Mathf.Sin(2f * Mathf.PI * 78f * t) * 0.24f
                            + Mathf.Sin(2f * Mathf.PI * 104f * t) * 0.12f;

                // Slow eerie LFO modulation
                float swell = 0.75f + 0.25f * Mathf.Sin(2f * Mathf.PI * 0.25f * t);

                // Subtle distant sonar distress ping near t = 0.4s..0.85s
                float ping = 0f;
                if (t >= 0.35f && t < 0.85f)
                {
                    float pt = t - 0.35f;
                    float env = Mathf.Sin(pt / 0.5f * Mathf.PI) * Mathf.Exp(-pt * 4.2f);
                    ping = Mathf.Sin(2f * Mathf.PI * 660f * pt) * env * 0.18f;
                }

                // Soft filtered air hiss
                float hiss = (Mathf.PerlinNoise(phase * 120f, 0.37f) * 2f - 1f) * 0.07f;

                data[i] = Mathf.Clamp((drone * swell + ping + hiss) * 0.55f, -0.9f, 0.9f);
            }

            AudioClip clip = AudioClip.Create("MainMenu_SciFiDrone", samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip CreateTickClip(string name, float freq, float duration)
        {
            const int sampleRate = 22050;
            float actualDuration = Mathf.Max(duration, 0.048f);
            int samples = Mathf.RoundToInt(sampleRate * actualDuration);
            float[] data = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                // Crisp mechanical relay transient + faint radio static crackle
                float relayEnv = Mathf.Exp(-t * 145f);
                float relaySweep = Mathf.Lerp(freq * 1.35f, 340f, Mathf.Clamp01(t * 75f));
                float relay = Mathf.Sin(2f * Mathf.PI * relaySweep * t) * relayEnv * 0.45f;

                float staticEnv = Mathf.Exp(-t * 58f);
                float radioStatic = (Mathf.PerlinNoise(t * 980f, 2.7f) * 2f - 1f) * staticEnv * 0.22f;

                data[i] = Mathf.Clamp(relay + radioStatic, -0.8f, 0.8f);
            }

            AudioClip clip = AudioClip.Create(name, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip CreateClickClip(string name)
        {
            const int sampleRate = 22050;
            const float duration = 0.115f;
            int samples = Mathf.RoundToInt(sampleRate * duration);
            float[] data = new float[samples];
            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / sampleRate;
                // Heavy analog bulkhead switch latch + low sub-bass thud
                float latchEnv = Mathf.Exp(-t * 95f);
                float latchFreq = Mathf.Lerp(780f, 210f, Mathf.Clamp01(t * 55f));
                float latch = Mathf.Sin(2f * Mathf.PI * latchFreq * t) * latchEnv * 0.48f;

                float thudEnv = Mathf.Exp(-t * 28f);
                float thudFreq = Mathf.Lerp(118f, 48f, Mathf.Clamp01(t * 18f));
                float thud = Mathf.Sin(2f * Mathf.PI * thudFreq * t) * thudEnv * 0.46f;

                float grit = (Mathf.PerlinNoise(t * 720f, 5.1f) * 2f - 1f) * Mathf.Exp(-t * 80f) * 0.14f;
                data[i] = Mathf.Clamp((latch + thud + grit) * 0.82f, -0.9f, 0.9f);
            }

            AudioClip clip = AudioClip.Create(name, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
