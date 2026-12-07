using System;
using UnityEngine;
using TheLastSignal.Core.Audio;

namespace TheLastSignal.Entities.Drone
{
    /// <summary>
    /// Runtime procedural audio generator for the Recon Drone & Drone Station.
    /// Synthesizes tactile sci-fi sound effects directly via AudioClip.Create with phase-integrated
    /// sweeps and click-free fade windows.
    /// </summary>
    public static class DroneAudioSynthesizer
    {
        private static AudioClip motorHumClip;
        private static AudioClip radarPingClip;
        private static AudioClip lowBatteryClip;
        private static AudioClip terminalEngageClip;
        private static AudioClip terminalDisengageClip;
        private static AudioClip accessDeniedClip;
        private static AudioClip collisionBumpClip;
        private static AudioClip flashBurstClip;
        private static AudioClip doorOverrideClip;
        private static AudioClip jamGlitchClip;

        private const int SampleRate = 44100;

        public static AudioClip GetMotorHumClip()
        {
            if (motorHumClip == null)
            {
                // Seamless 1.0s looping dual-rotor quad-copter drone hum (exact integer cycles)
                int length = SampleRate;
                float[] samples = new float[length];
                for (int i = 0; i < length; i++)
                {
                    float t = (float)i / SampleRate;
                    float f1 = Mathf.Sin(2f * Mathf.PI * 140f * t) * 0.35f;
                    float f2 = Mathf.Sin(2f * Mathf.PI * 280f * t) * 0.18f;
                    float mod = 0.8f + 0.2f * Mathf.Sin(2f * Mathf.PI * 35f * t);
                    float whine = Mathf.Sin(2f * Mathf.PI * 840f * t) * 0.04f;

                    samples[i] = (f1 + f2 + whine) * mod * 0.36f;
                }
                motorHumClip = AudioClip.Create("Drone_MotorHum_Loop", length, 1, SampleRate, false);
                motorHumClip.SetData(samples, 0);
            }
            return motorHumClip;
        }

        public static AudioClip GetRadarPingClip()
        {
            if (radarPingClip == null)
            {
                float duration = 0.16f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float phase = 0f;
                for (int i = 0; i < length; i++)
                {
                    float progress = (float)i / length;
                    float freq = Mathf.Lerp(1050f, 1680f, progress);
                    phase += 2f * Mathf.PI * freq / SampleRate;
                    float envelope = Mathf.Exp(-progress * 7.5f);
                    samples[i] = Mathf.Sin(phase) * envelope * 0.38f;
                }
                radarPingClip = ProceduralAudioUtility.BuildClip("Drone_RadarPing", samples, SampleRate, 0.004f, 0.015f, 0.72f);
            }
            return radarPingClip;
        }

        public static AudioClip GetLowBatteryClip()
        {
            if (lowBatteryClip == null)
            {
                float duration = 0.22f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                for (int i = 0; i < length; i++)
                {
                    float t = (float)i / SampleRate;
                    bool pip1 = t < 0.08f;
                    bool pip2 = t > 0.12f && t < 0.20f;
                    float env = pip1 ? Mathf.Sin(t / 0.08f * Mathf.PI) : (pip2 ? Mathf.Sin((t - 0.12f) / 0.08f * Mathf.PI) : 0f);
                    samples[i] = Mathf.Sin(2f * Mathf.PI * 880f * t) * env * 0.32f;
                }
                lowBatteryClip = ProceduralAudioUtility.BuildClip("Drone_LowBattery_Alert", samples, SampleRate, 0.003f, 0.01f, 0.70f);
            }
            return lowBatteryClip;
        }

        public static AudioClip GetTerminalEngageClip()
        {
            if (terminalEngageClip == null)
            {
                float duration = 0.35f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float phase = 0f;
                for (int i = 0; i < length; i++)
                {
                    float progress = (float)i / length;
                    float freq = Mathf.Lerp(160f, 520f, progress * progress);
                    phase += 2f * Mathf.PI * freq / SampleRate;
                    float env = Mathf.Sin(progress * Mathf.PI);
                    samples[i] = Mathf.Sin(phase) * env * 0.40f;
                }
                terminalEngageClip = ProceduralAudioUtility.BuildClip("Drone_TerminalEngage", samples, SampleRate, 0.006f, 0.02f, 0.75f);
            }
            return terminalEngageClip;
        }

        public static AudioClip GetTerminalDisengageClip()
        {
            if (terminalDisengageClip == null)
            {
                float duration = 0.3f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float phase = 0f;
                for (int i = 0; i < length; i++)
                {
                    float progress = (float)i / length;
                    float freq = Mathf.Lerp(480f, 140f, progress);
                    phase += 2f * Mathf.PI * freq / SampleRate;
                    float env = Mathf.Sin(progress * Mathf.PI);
                    samples[i] = Mathf.Sin(phase) * env * 0.35f;
                }
                terminalDisengageClip = ProceduralAudioUtility.BuildClip("Drone_TerminalDisengage", samples, SampleRate, 0.006f, 0.02f, 0.72f);
            }
            return terminalDisengageClip;
        }

        public static AudioClip GetAccessDeniedClip()
        {
            if (accessDeniedClip == null)
            {
                float duration = 0.22f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float phase = 0f;
                for (int i = 0; i < length; i++)
                {
                    float progress = (float)i / length;
                    phase += 2f * Mathf.PI * 115f / SampleRate;
                    float raw = ProceduralAudioUtility.SoftSquare(phase);
                    float env = 1f - progress;
                    samples[i] = raw * env * 0.35f;
                }
                accessDeniedClip = ProceduralAudioUtility.BuildClip("Drone_AccessDenied", samples, SampleRate, 0.005f, 0.015f, 0.70f);
            }
            return accessDeniedClip;
        }

        public static AudioClip GetCollisionBumpClip()
        {
            if (collisionBumpClip == null)
            {
                float duration = 0.12f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float phase = 0f;
                float lp = 0f;
                for (int i = 0; i < length; i++)
                {
                    float progress = (float)i / length;
                    float freq = Mathf.Lerp(180f, 60f, progress);
                    phase += 2f * Mathf.PI * freq / SampleRate;
                    float env = Mathf.Exp(-progress * 15f);
                    lp = lp * 0.75f + ProceduralAudioUtility.HashNoise(i, 81u) * 0.25f;
                    samples[i] = (Mathf.Sin(phase) * 0.65f + lp * 0.35f) * env * 0.50f;
                }
                collisionBumpClip = ProceduralAudioUtility.BuildClip("Drone_CollisionBump", samples, SampleRate, 0.003f, 0.012f, 0.74f);
            }
            return collisionBumpClip;
        }

        public static AudioClip GetFlashBurstClip()
        {
            if (flashBurstClip == null)
            {
                float duration = 0.34f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float phase = 0f;
                float hp = 0f;
                float prevNoise = 0f;
                for (int i = 0; i < length; i++)
                {
                    float p = (float)i / length;
                    float freq = Mathf.Lerp(2100f, 440f, p * p);
                    phase += 2f * Mathf.PI * freq / SampleRate;
                    float n = ProceduralAudioUtility.HashNoise(i, 913u);
                    hp = 0.7f * (hp + n - prevNoise);
                    prevNoise = n;
                    float pop = Mathf.Exp(-p * 18f);
                    float tail = Mathf.Exp(-p * 4.8f);
                    samples[i] = (Mathf.Sin(phase) * tail * 0.45f) + (hp * pop * 0.42f);
                }
                flashBurstClip = ProceduralAudioUtility.BuildClip("Drone_UVFlashBurst", samples, SampleRate, 0.002f, 0.02f, 0.78f);
            }
            return flashBurstClip;
        }

        public static AudioClip GetDoorOverrideClip()
        {
            if (doorOverrideClip == null)
            {
                float duration = 0.19f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float phase = 0f;
                for (int i = 0; i < length; i++)
                {
                    float t = (float)i / SampleRate;
                    float freq = t < 0.06f ? 820f : (t < 0.12f ? 1160f : 1480f);
                    phase += 2f * Mathf.PI * freq / SampleRate;
                    float localT = (t % 0.06f) / 0.06f;
                    float env = Mathf.Sin(Mathf.Clamp01(localT) * Mathf.PI) * 0.38f;
                    samples[i] = Mathf.Sin(phase) * env;
                }
                doorOverrideClip = ProceduralAudioUtility.BuildClip("Drone_DoorOverride", samples, SampleRate, 0.003f, 0.012f, 0.72f);
            }
            return doorOverrideClip;
        }

        public static AudioClip GetJamGlitchClip()
        {
            if (jamGlitchClip == null)
            {
                float duration = 0.42f;
                int length = Mathf.FloorToInt(SampleRate * duration);
                float[] samples = new float[length];
                float phase = 0f;
                for (int i = 0; i < length; i++)
                {
                    float p = (float)i / length;
                    float freq = Mathf.Lerp(540f, 88f, p) + Mathf.Sin(p * 48f) * 95f;
                    phase += 2f * Mathf.PI * freq / SampleRate;
                    float crunch = ProceduralAudioUtility.HashNoise(i / 6, 409u);
                    float env = (1f - p) * (0.65f + 0.35f * Mathf.Sin(p * 32f));
                    samples[i] = (ProceduralAudioUtility.SoftSquare(phase) * 0.42f + crunch * 0.36f) * env;
                }
                jamGlitchClip = ProceduralAudioUtility.BuildClip("Drone_ShadeJam", samples, SampleRate, 0.003f, 0.025f, 0.78f);
            }
            return jamGlitchClip;
        }
    }
}
