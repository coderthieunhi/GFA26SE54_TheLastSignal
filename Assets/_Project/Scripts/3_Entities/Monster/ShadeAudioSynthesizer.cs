using System;
using UnityEngine;
using TheLastSignal.Core.Audio;

namespace TheLastSignal.Entities.Monster
{
    /// <summary>
    /// Procedural audio generator for The Shade (Monster/Hunter role).
    /// Synthesizes visceral claw slashes, flesh impacts, shadow dashes, footsteps, and predator growls
    /// directly in memory via AudioClip.Create with phase-integrated sweeps and click-free envelopes.
    /// </summary>
    public static class ShadeAudioSynthesizer
    {
        private static AudioClip clawSlashClip;
        private static AudioClip fleshImpactClip;
        private static AudioClip shadowDashClip;
        private static AudioClip shadeGrowlClip;
        private static AudioClip clawScrapeClip;
        private static readonly AudioClip[] shadeStepClips = new AudioClip[4];
        private static int lastShadeStepIndex = -1;
        private static AudioClip survivorPainClip;
        private static AudioClip empStunClip;

        private const int SampleRate = 44100;

        /// <summary>Sharp cutting metallic whoosh with guttural predator snarl attack (0.24s).</summary>
        public static AudioClip GetClawSlashClip()
        {
            if (clawSlashClip == null)
            {
                float duration = 0.24f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float pTone = 0f;
                float lpNoise = 0f;

                for (int i = 0; i < length; i++)
                {
                    float t = (float)i / SampleRate;
                    float progress = t / duration;

                    float freq = Mathf.Lerp(980f, 140f, progress);
                    pTone += 2f * Mathf.PI * freq / SampleRate;
                    float tone = Mathf.Sin(pTone);

                    float snarl = Mathf.Sin(2f * Mathf.PI * 120f * t * (1f + 0.3f * Mathf.Sin(2f * Mathf.PI * 40f * t)));

                    float raw = ProceduralAudioUtility.HashNoise(i, 101u);
                    lpNoise = lpNoise * 0.55f + raw * 0.45f;
                    float noise = lpNoise * Mathf.Exp(-progress * 10f);

                    float env = Mathf.Sin(progress * Mathf.PI);
                    samples[i] = (tone * 0.46f + snarl * 0.28f + noise * 0.34f) * env * 0.85f;
                }

                clawSlashClip = ProceduralAudioUtility.BuildClip("Shade_ClawSlash", samples, SampleRate, 0.004f, 0.015f, 0.85f);
            }
            return clawSlashClip;
        }

        /// <summary>Brutal, wet flesh impact with bone-crunch and deep sub-bass (0.30s).</summary>
        public static AudioClip GetFleshImpactClip()
        {
            if (fleshImpactClip == null)
            {
                float duration = 0.30f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float pSquelch = 0f;
                float lpCrunch = 0f;

                for (int i = 0; i < length; i++)
                {
                    float t = (float)i / SampleRate;
                    float progress = t / duration;

                    float thud = Mathf.Sin(2f * Mathf.PI * 52f * t) * Mathf.Exp(-progress * 12f);

                    float raw = ProceduralAudioUtility.HashNoise(i, 202u);
                    lpCrunch = lpCrunch * 0.60f + raw * 0.40f;
                    float crunch = (Mathf.Sin(2f * Mathf.PI * 360f * t) * 0.65f + lpCrunch * 0.45f) * Mathf.Exp(-progress * 18f);

                    float sFreq = Mathf.Lerp(560f, 120f, progress);
                    pSquelch += 2f * Mathf.PI * sFreq / SampleRate;
                    float squelch = Mathf.Sin(pSquelch) * (0.6f + 0.4f * lpCrunch) * Mathf.Exp(-progress * 9f);

                    samples[i] = thud * 0.62f + crunch * 0.46f + squelch * 0.28f;
                }

                fleshImpactClip = ProceduralAudioUtility.BuildClip("Shade_FleshImpact", samples, SampleRate, 0.004f, 0.025f, 0.86f);
            }
            return fleshImpactClip;
        }

        /// <summary>Sub-bass vacuum whoosh when dashing through shadows (0.32s).</summary>
        public static AudioClip GetShadowDashClip()
        {
            if (shadowDashClip == null)
            {
                float duration = 0.32f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float pTone = 0f;
                float lp = 0f;

                for (int i = 0; i < length; i++)
                {
                    float progress = (float)i / length;
                    float freq = Mathf.Lerp(260f, 42f, progress);
                    pTone += 2f * Mathf.PI * freq / SampleRate;
                    float tone = Mathf.Sin(pTone);

                    lp = lp * 0.85f + ProceduralAudioUtility.HashNoise(i, 303u) * 0.15f;
                    float rumble = lp * 0.42f;

                    float env = Mathf.Sin(progress * Mathf.PI);
                    samples[i] = (tone * 0.68f + rumble * 0.35f) * env * 0.85f;
                }

                shadowDashClip = ProceduralAudioUtility.BuildClip("Shade_ShadowDash", samples, SampleRate, 0.008f, 0.03f, 0.84f);
            }
            return shadowDashClip;
        }

        /// <summary>Metal claw scraping floor brake sound upon dash landing or door scratch (0.20s).</summary>
        public static AudioClip GetClawScrapeClip()
        {
            if (clawScrapeClip == null)
            {
                float duration = 0.20f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float pMetal = 0f;
                float lp = 0f;

                for (int i = 0; i < length; i++)
                {
                    float progress = (float)i / length;
                    float freq = Mathf.Lerp(1100f, 420f, progress);
                    pMetal += 2f * Mathf.PI * freq / SampleRate;

                    lp = lp * 0.65f + ProceduralAudioUtility.HashNoise(i, 404u) * 0.35f;
                    float metal = Mathf.Sin(pMetal) * (0.72f + 0.28f * lp);
                    float env = Mathf.Exp(-progress * 8f);

                    samples[i] = metal * env * 0.65f;
                }

                clawScrapeClip = ProceduralAudioUtility.BuildClip("Shade_ClawScrape", samples, SampleRate, 0.004f, 0.02f, 0.78f);
            }
            return clawScrapeClip;
        }

        /// <summary>Weighted stalker footstep thud with subtle damped chitin scrape (4 non-repeating variants).</summary>
        public static AudioClip GetShadeStepClip()
        {
            int idx = UnityEngine.Random.Range(0, shadeStepClips.Length);
            if (idx == lastShadeStepIndex)
            {
                idx = (idx + UnityEngine.Random.Range(1, shadeStepClips.Length)) % shadeStepClips.Length;
            }
            lastShadeStepIndex = idx;

            if (shadeStepClips[idx] == null)
            {
                shadeStepClips[idx] = BuildShadeStepVariant(idx);
            }
            return shadeStepClips[idx];
        }

        private static AudioClip BuildShadeStepVariant(int variant)
        {
            float[] durations = { 0.135f, 0.150f, 0.142f, 0.158f };
            float[] startFreqs = { 105f, 94f, 114f, 99f };
            float[] endFreqs = { 38f, 34f, 41f, 36f };
            float[] dampings = { 0.78f, 0.82f, 0.75f, 0.80f };

            float duration = durations[variant % durations.Length];
            int length = Mathf.FloorToInt(SampleRate * duration);
            float[] samples = new float[length];
            float pThud = 0f;
            float lp1 = 0f;
            float lp2 = 0f;
            float prevLp = 0f;
            uint seed = (uint)(505 + variant * 37);
            float lpAlpha = dampings[variant % dampings.Length];

            for (int i = 0; i < length; i++)
            {
                float sec = (float)i / SampleRate;
                float progress = (float)i / length;
                float freq = Mathf.Lerp(startFreqs[variant % startFreqs.Length], endFreqs[variant % endFreqs.Length], progress);
                pThud += 2f * Mathf.PI * freq / SampleRate;

                float raw = ProceduralAudioUtility.HashNoise(i, seed);
                lp1 = lp1 * lpAlpha + raw * (1f - lpAlpha);
                lp2 = lp2 * 0.70f + lp1 * 0.30f;
                float bandScrape = lp2 - prevLp * 0.6f;
                prevLp = lp2;

                float body = Mathf.Sin(pThud) * 0.80f + ProceduralAudioUtility.SoftSquare(pThud) * 0.20f;
                float thump = body * Mathf.Exp(-progress * 9.5f) * 0.62f;

                float lateSec = Mathf.Max(0f, sec - 0.024f);
                float lateEnv = sec >= 0.024f ? Mathf.Exp(-lateSec * 36f) : 0f;
                float chitinScrape = bandScrape * lateEnv * 0.34f;
                float heelNoise = lp2 * Mathf.Exp(-progress * 14f) * 0.26f;

                samples[i] = thump + heelNoise + chitinScrape;
            }

            return ProceduralAudioUtility.BuildClip($"Shade_Footstep_{variant}", samples, SampleRate, 0.005f, 0.024f, 0.80f);
        }

        /// <summary>Gasping pain groan when Survivor is violently struck (0.25s).</summary>
        public static AudioClip GetSurvivorPainClip()
        {
            if (survivorPainClip == null)
            {
                float duration = 0.25f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float pVoc = 0f;
                float lp = 0f;

                for (int i = 0; i < length; i++)
                {
                    float progress = (float)i / length;
                    float f = Mathf.Lerp(180f, 92f, progress);
                    pVoc += 2f * Mathf.PI * f / SampleRate;
                    float vocal = Mathf.Sin(pVoc) + 0.45f * Mathf.Sin(pVoc * 2f);

                    lp = lp * 0.70f + ProceduralAudioUtility.HashNoise(i, 606u) * 0.30f;
                    float env = Mathf.Sin(progress * Mathf.PI) * Mathf.Exp(-progress * 3.8f);
                    samples[i] = (vocal * 0.62f + lp * 0.28f) * env * 0.70f;
                }

                survivorPainClip = ProceduralAudioUtility.BuildClip("Survivor_Pain", samples, SampleRate, 0.006f, 0.025f, 0.78f);
            }
            return survivorPainClip;
        }

        /// <summary>Low menacing guttural predator growl (0.55s).</summary>
        public static AudioClip GetShadeGrowlClip()
        {
            if (shadeGrowlClip == null)
            {
                float duration = 0.55f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];

                for (int i = 0; i < length; i++)
                {
                    float t = (float)i / SampleRate;
                    float progress = t / duration;

                    float tremolo = 0.62f + 0.38f * Mathf.Sin(2f * Mathf.PI * 18f * t);
                    float growl = (Mathf.Sin(2f * Mathf.PI * 55f * t) * 0.75f + Mathf.Sin(2f * Mathf.PI * 110f * t) * 0.25f) * tremolo;

                    float env = Mathf.Sin(progress * Mathf.PI);
                    samples[i] = growl * env * 0.65f;
                }

                shadeGrowlClip = ProceduralAudioUtility.BuildClip("Shade_Growl", samples, SampleRate, 0.015f, 0.04f, 0.75f);
            }
            return shadeGrowlClip;
        }

        /// <summary>High-voltage EMP shockwave capacitor discharge & electric arc disruption (0.55s).</summary>
        public static AudioClip GetEmpStunClip()
        {
            if (empStunClip == null)
            {
                float duration = 0.55f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float pThump = 0f;
                float pChirp = 0f;
                float lpSpark = 0f;

                for (int i = 0; i < length; i++)
                {
                    float t = (float)i / SampleRate;
                    float progress = t / duration;

                    float thumpFreq = Mathf.Lerp(115f, 38f, Mathf.Clamp01(progress * 2.2f));
                    pThump += 2f * Mathf.PI * thumpFreq / SampleRate;
                    float thump = Mathf.Sin(pThump) * Mathf.Exp(-progress * 6.5f);

                    float chirpFreq = Mathf.Lerp(1900f, 320f, progress);
                    pChirp += 2f * Mathf.PI * chirpFreq / SampleRate;
                    float chirp = Mathf.Sin(pChirp) * Mathf.Exp(-progress * 5.2f);

                    float crackleMod = 0.45f + 0.55f * (0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * 52f * t));
                    lpSpark = lpSpark * 0.60f + ProceduralAudioUtility.HashNoise(i, 707u) * 0.40f;
                    float sparkNoise = lpSpark * crackleMod * Mathf.Exp(-progress * 3.8f);

                    samples[i] = thump * 0.60f + chirp * 0.36f + sparkNoise * 0.30f;
                }

                empStunClip = ProceduralAudioUtility.BuildClip("EMP_Shockwave_Stun", samples, SampleRate, 0.004f, 0.03f, 0.85f);
            }
            return empStunClip;
        }
    }
}
