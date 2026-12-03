using UnityEngine;
using TheLastSignal.Core.Bootstrap;

namespace TheLastSignal.Core.Audio
{
    /// <summary>
    /// Centralized gameplay & terminal audio synthesizer and throttle controller.
    /// Fills missing gameplay audio cues (footsteps, stamina breath, flashlight switch, health/revive/escape,
    /// sanity tension cues, terminals, facility power brownout, station completion, reactor lever/countdown/explosion,
    /// and match victory/defeat stingers) while enforcing cooldowns so no cue ever spams or clips.
    /// </summary>
    public sealed class GameAudioDirector : MonoBehaviour
    {
        public enum HealthCue
        {
            Hurt,
            Downed,
            Heal,
            ReviveComplete,
            Escaped
        }

        private static GameAudioDirector instance;

        private const int Rate = ProceduralAudioUtility.DefaultSampleRate;

        // Cached procedural clips
        private AudioClip footstepA;
        private AudioClip footstepB;
        private AudioClip sprintStepA;
        private AudioClip sprintStepB;
        private AudioClip staminaGaspClip;
        private AudioClip flashlightOnClip;
        private AudioClip flashlightOffClip;
        private AudioClip hurtClip;
        private AudioClip downedClip;
        private AudioClip healClip;
        private AudioClip reviveClip;
        private AudioClip escapeClip;
        private AudioClip sanityPulseClip;
        private AudioClip sanityMurmurClip;
        private AudioClip terminalOpenClip;
        private AudioClip terminalCloseClip;
        private AudioClip terminalSwitchClip;
        private AudioClip terminalAlertClip;
        private AudioClip stationInteractClip;
        private AudioClip stationDeniedClip;
        private AudioClip stationRestoredClip;
        private AudioClip lightClunkClip;
        private AudioClip brownoutClip;
        private AudioClip powerRestoreClip;
        private AudioClip reactorLeverClip;
        private AudioClip reactorHeartbeatClip;
        private AudioClip evacKlaxonPulseClip;
        private AudioClip countdownTickClip;
        private AudioClip countdownFinalTickClip;
        private AudioClip meltdownBoomClip;
        private AudioClip victoryFanfareClip;
        private AudioClip defeatStingClip;

        // Throttle timestamps (unscaledTime) to eliminate repetitive audio annoyance
        private float lastFootstepTime = -10f;
        private bool footstepToggle;
        private float lastGaspTime = -10f;
        private float lastHurtTime = -10f;
        private float lastSanityCueTime = -10f;
        private float lastTerminalAlertTime = -10f;
        private float lastDeniedTime = -10f;
        private float lastBrownoutTime = -10f;
        private float lastReactorActivatedTime = -10f;
        private int lastCountdownTickSec = -1;
        private int lastEvacKlaxonBucket = -1;

        public static GameAudioDirector EnsureExists()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return null;
            if (instance != null) return instance;

            GameObject go = new GameObject("GameAudioDirector");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<GameAudioDirector>();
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
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
            DestroyClip(ref footstepA);
            DestroyClip(ref footstepB);
            DestroyClip(ref sprintStepA);
            DestroyClip(ref sprintStepB);
            DestroyClip(ref staminaGaspClip);
            DestroyClip(ref flashlightOnClip);
            DestroyClip(ref flashlightOffClip);
            DestroyClip(ref hurtClip);
            DestroyClip(ref downedClip);
            DestroyClip(ref healClip);
            DestroyClip(ref reviveClip);
            DestroyClip(ref escapeClip);
            DestroyClip(ref sanityPulseClip);
            DestroyClip(ref sanityMurmurClip);
            DestroyClip(ref terminalOpenClip);
            DestroyClip(ref terminalCloseClip);
            DestroyClip(ref terminalSwitchClip);
            DestroyClip(ref terminalAlertClip);
            DestroyClip(ref stationInteractClip);
            DestroyClip(ref stationDeniedClip);
            DestroyClip(ref stationRestoredClip);
            DestroyClip(ref lightClunkClip);
            DestroyClip(ref brownoutClip);
            DestroyClip(ref powerRestoreClip);
            DestroyClip(ref reactorLeverClip);
            DestroyClip(ref reactorHeartbeatClip);
            DestroyClip(ref evacKlaxonPulseClip);
            DestroyClip(ref countdownTickClip);
            DestroyClip(ref countdownFinalTickClip);
            DestroyClip(ref meltdownBoomClip);
            DestroyClip(ref victoryFanfareClip);
            DestroyClip(ref defeatStingClip);
        }

        private static void DestroyClip(ref AudioClip clip)
        {
            if (clip != null)
            {
                Destroy(clip);
                clip = null;
            }
        }

        // ------------------------------------------------------------------ Public Playback API

        public static void PlayFootstep(Vector3 worldPos, bool isLocal, bool isSprinting)
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;

            float interval = isSprinting ? 0.27f : 0.41f;
            if (isLocal && Time.time - dir.lastFootstepTime < interval * 0.85f) return;
            if (isLocal) dir.lastFootstepTime = Time.time;

            if (dir.footstepA == null) dir.footstepA = BuildFootstepClip("Deck_WalkA", 114f, 1u, false);
            if (dir.footstepB == null) dir.footstepB = BuildFootstepClip("Deck_WalkB", 100f, 2u, false);
            if (dir.sprintStepA == null) dir.sprintStepA = BuildFootstepClip("Deck_SprintA", 156f, 3u, true);
            if (dir.sprintStepB == null) dir.sprintStepB = BuildFootstepClip("Deck_SprintB", 138f, 4u, true);

            dir.footstepToggle = !dir.footstepToggle;
            AudioClip clip = isSprinting
                ? (dir.footstepToggle ? dir.sprintStepA : dir.sprintStepB)
                : (dir.footstepToggle ? dir.footstepA : dir.footstepB);
            float pitch = (isSprinting ? 1.04f : 0.98f) * Random.Range(0.93f, 1.07f);
            float vol = isSprinting ? 0.44f : 0.42f;

            if (isLocal)
            {
                ProceduralAudioUtility.PlayUiOneShot(clip, vol, pitch);
            }
            else
            {
                float minDist = isSprinting ? 2.6f : 2.2f;
                float maxDist = isSprinting ? 17.5f : 13.5f;
                ProceduralAudioUtility.PlayWorldOneShot(clip, worldPos, vol * 0.92f, pitch, minDist, maxDist);
            }
        }

        public static void PlayStaminaGasp()
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null || Time.unscaledTime - dir.lastGaspTime < 3.2f) return;
            dir.lastGaspTime = Time.unscaledTime;

            if (dir.staminaGaspClip == null) dir.staminaGaspClip = BuildStaminaGaspClip();
            ProceduralAudioUtility.PlayUiOneShot(dir.staminaGaspClip, 0.24f, Random.Range(0.95f, 1.05f));
        }

        public static void PlayFlashlightSwitch(bool turnedOn)
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;

            if (turnedOn)
            {
                if (dir.flashlightOnClip == null) dir.flashlightOnClip = BuildSwitchClip("Flashlight_On", 1650f, 920f);
                ProceduralAudioUtility.PlayUiOneShot(dir.flashlightOnClip, 0.34f, 1.0f);
            }
            else
            {
                if (dir.flashlightOffClip == null) dir.flashlightOffClip = BuildSwitchClip("Flashlight_Off", 1180f, 640f);
                ProceduralAudioUtility.PlayUiOneShot(dir.flashlightOffClip, 0.30f, 1.0f);
            }
        }

        public static void PlayHealthEvent(HealthCue cue, Vector3 worldPos, bool isLocal)
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;

            switch (cue)
            {
                case HealthCue.Hurt:
                    if (Time.unscaledTime - dir.lastHurtTime < 0.25f) return;
                    dir.lastHurtTime = Time.unscaledTime;
                    if (dir.hurtClip == null) dir.hurtClip = BuildHurtClip();
                    if (isLocal) ProceduralAudioUtility.PlayUiOneShot(dir.hurtClip, 0.42f, Random.Range(0.94f, 1.06f));
                    else ProceduralAudioUtility.PlayWorldOneShot(dir.hurtClip, worldPos, 0.45f, 1f, 2f, 14f);
                    break;

                case HealthCue.Downed:
                    if (dir.downedClip == null) dir.downedClip = BuildDownedClip();
                    if (isLocal) ProceduralAudioUtility.PlayUiOneShot(dir.downedClip, 0.56f, 1f);
                    else ProceduralAudioUtility.PlayWorldOneShot(dir.downedClip, worldPos, 0.60f, 1f, 2.5f, 18f);
                    break;

                case HealthCue.Heal:
                    if (dir.healClip == null) dir.healClip = BuildHealClip();
                    if (isLocal) ProceduralAudioUtility.PlayUiOneShot(dir.healClip, 0.36f, 1f);
                    else ProceduralAudioUtility.PlayWorldOneShot(dir.healClip, worldPos, 0.36f, 1f, 2f, 14f);
                    break;

                case HealthCue.ReviveComplete:
                    if (dir.reviveClip == null) dir.reviveClip = BuildChordClip("Player_Revived", new[] { 392f, 493.88f, 587.33f }, 0.45f, 0.06f);
                    if (isLocal) ProceduralAudioUtility.PlayUiOneShot(dir.reviveClip, 0.46f, 1f);
                    else ProceduralAudioUtility.PlayWorldOneShot(dir.reviveClip, worldPos, 0.50f, 1f, 2f, 16f);
                    break;

                case HealthCue.Escaped:
                    if (dir.escapeClip == null) dir.escapeClip = BuildChordClip("Player_Escaped", new[] { 440f, 554.37f, 659.25f, 880f }, 0.65f, 0.07f);
                    if (isLocal) ProceduralAudioUtility.PlayUiOneShot(dir.escapeClip, 0.48f, 1f);
                    else ProceduralAudioUtility.PlayWorldOneShot(dir.escapeClip, worldPos, 0.42f, 1f, 2f, 15f);
                    break;
            }
        }

        public static void PlaySanityThresholdCue(bool isBreakingOrSevere)
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null || Time.unscaledTime - dir.lastSanityCueTime < 2.5f) return;
            dir.lastSanityCueTime = Time.unscaledTime;

            if (dir.sanityPulseClip == null) dir.sanityPulseClip = BuildSanityPulseClip();
            ProceduralAudioUtility.PlayUiOneShot(dir.sanityPulseClip, isBreakingOrSevere ? 0.32f : 0.22f, isBreakingOrSevere ? 0.90f : 1.0f);
        }

        public static void PlaySanityMurmur()
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null || Time.unscaledTime - dir.lastSanityCueTime < 10.0f) return;
            dir.lastSanityCueTime = Time.unscaledTime;

            if (dir.sanityMurmurClip == null) dir.sanityMurmurClip = BuildSanityMurmurClip();
            ProceduralAudioUtility.PlayUiOneShot(dir.sanityMurmurClip, 0.20f, Random.Range(0.90f, 1.08f));
        }

        public static void PlayTerminalOpen()
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;
            if (dir.terminalOpenClip == null) dir.terminalOpenClip = BuildSweepClip("Terminal_Open", 320f, 760f, 0.14f, 0.42f);
            ProceduralAudioUtility.PlayUiOneShot(dir.terminalOpenClip, 0.34f, 1f);
        }

        public static void PlayTerminalClose()
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;
            if (dir.terminalCloseClip == null) dir.terminalCloseClip = BuildSweepClip("Terminal_Close", 540f, 220f, 0.12f, 0.38f);
            ProceduralAudioUtility.PlayUiOneShot(dir.terminalCloseClip, 0.30f, 1f);
        }

        public static void PlayTerminalSwitch()
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;
            if (dir.terminalSwitchClip == null) dir.terminalSwitchClip = BuildSwitchClip("Terminal_Switch", 1250f, 780f);
            ProceduralAudioUtility.PlayUiOneShot(dir.terminalSwitchClip, 0.26f, Random.Range(0.96f, 1.04f));
        }

        public static void PlayTerminalThreatAlert()
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null || Time.unscaledTime - dir.lastTerminalAlertTime < 2.2f) return;
            dir.lastTerminalAlertTime = Time.unscaledTime;
            if (dir.terminalAlertClip == null) dir.terminalAlertClip = BuildSweepClip("Terminal_Alert", 760f, 520f, 0.18f, 0.40f);
            ProceduralAudioUtility.PlayUiOneShot(dir.terminalAlertClip, 0.32f, 1f);
        }

        public static void PlayStationInteract(bool allowed)
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;
            if (allowed)
            {
                if (dir.stationInteractClip == null) dir.stationInteractClip = BuildSwitchClip("Station_Interact", 960f, 620f);
                ProceduralAudioUtility.PlayUiOneShot(dir.stationInteractClip, 0.32f, 1f);
            }
            else
            {
                if (Time.unscaledTime - dir.lastDeniedTime < 0.35f) return;
                dir.lastDeniedTime = Time.unscaledTime;
                if (dir.stationDeniedClip == null) dir.stationDeniedClip = BuildDeniedClip("Station_Denied");
                ProceduralAudioUtility.PlayUiOneShot(dir.stationDeniedClip, 0.32f, 1f);
            }
        }

        public static void PlayStationRestored(Vector3 worldPos)
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;
            if (dir.stationRestoredClip == null) dir.stationRestoredClip = BuildChordClip("Station_Restored", new[] { 329.63f, 415.30f, 493.88f, 659.25f }, 0.72f, 0.06f);
            ProceduralAudioUtility.PlayWorldOneShot(dir.stationRestoredClip, worldPos, 0.52f, 1f, 3f, 20f);
        }

        public static void PlayLightRelayClunk(Vector3 worldPos)
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;
            if (dir.lightClunkClip == null) dir.lightClunkClip = BuildSwitchClip("Light_RelayClunk", 620f, 180f);
            ProceduralAudioUtility.PlayWorldOneShot(dir.lightClunkClip, worldPos, 0.34f, Random.Range(0.94f, 1.06f), 2f, 14f);
        }

        public static void PlayFacilityBrownout(bool recovering)
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null || Time.unscaledTime - dir.lastBrownoutTime < 1.0f) return;
            dir.lastBrownoutTime = Time.unscaledTime;

            if (recovering)
            {
                if (dir.powerRestoreClip == null) dir.powerRestoreClip = BuildSweepClip("Facility_PowerRestore", 95f, 280f, 0.45f, 0.42f);
                ProceduralAudioUtility.PlayUiOneShot(dir.powerRestoreClip, 0.34f, 1f);
            }
            else
            {
                if (dir.brownoutClip == null) dir.brownoutClip = BuildSweepClip("Facility_Brownout", 240f, 52f, 0.55f, 0.45f);
                ProceduralAudioUtility.PlayUiOneShot(dir.brownoutClip, 0.38f, 1f);
            }
        }

        public static void PlayReactorActivated()
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null || Time.unscaledTime - dir.lastReactorActivatedTime < 1.5f) return;
            dir.lastReactorActivatedTime = Time.unscaledTime;
            if (dir.reactorLeverClip == null) dir.reactorLeverClip = BuildReactorLeverClip();
            ProceduralAudioUtility.PlayUiOneShot(dir.reactorLeverClip, 0.54f, 1f);
            dir.lastCountdownTickSec = -1;
            dir.lastEvacKlaxonBucket = -1;
        }

        public static void PlayEvacTimerFeedback(int secondsRemaining)
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null || secondsRemaining <= 0) return;

            // Periodic low-stress klaxon pulse every 12 seconds above final 10s
            if (secondsRemaining > 10)
            {
                int bucket = secondsRemaining / 12;
                if (bucket != dir.lastEvacKlaxonBucket)
                {
                    dir.lastEvacKlaxonBucket = bucket;
                    if (dir.evacKlaxonPulseClip == null) dir.evacKlaxonPulseClip = BuildSweepClip("Evac_DistantPulse", 560f, 410f, 0.32f, 0.35f);
                    ProceduralAudioUtility.PlayUiOneShot(dir.evacKlaxonPulseClip, 0.24f, 1f);
                }
                return;
            }

            // Crisp countdown pips only during final 10 seconds
            if (secondsRemaining != dir.lastCountdownTickSec)
            {
                dir.lastCountdownTickSec = secondsRemaining;
                if (secondsRemaining <= 3)
                {
                    if (dir.countdownFinalTickClip == null) dir.countdownFinalTickClip = BuildSwitchClip("Evac_TickUrgent", 1240f, 920f);
                    ProceduralAudioUtility.PlayUiOneShot(dir.countdownFinalTickClip, 0.38f, 1.0f);
                }
                else
                {
                    if (dir.countdownTickClip == null) dir.countdownTickClip = BuildSwitchClip("Evac_Tick", 920f, 680f);
                    ProceduralAudioUtility.PlayUiOneShot(dir.countdownTickClip, 0.28f, 1.0f);
                }
            }
        }

        public static void PlayMeltdownExplosion()
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;
            ProceduralAudioUtility.StopAllWorldOneShots();
            if (dir.meltdownBoomClip == null) dir.meltdownBoomClip = BuildExplosionClip();
            ProceduralAudioUtility.PlayUiOneShot(dir.meltdownBoomClip, 0.68f, 1f);
        }

        public static void PlayMatchResult(bool victory)
        {
            GameAudioDirector dir = EnsureExists();
            if (dir == null) return;
            if (victory)
            {
                if (dir.victoryFanfareClip == null) dir.victoryFanfareClip = BuildChordClip("Match_Victory", new[] { 261.63f, 329.63f, 392.00f, 523.25f, 659.25f }, 0.95f, 0.08f);
                ProceduralAudioUtility.PlayUiOneShot(dir.victoryFanfareClip, 0.52f, 1f);
            }
            else
            {
                if (dir.defeatStingClip == null) dir.defeatStingClip = BuildDefeatClip();
                ProceduralAudioUtility.PlayUiOneShot(dir.defeatStingClip, 0.52f, 1f);
            }
        }

        // ------------------------------------------------------------------ Procedural Clip Builders

        private static AudioClip BuildFootstepClip(string name, float baseHz, uint seed, bool isSprinting)
        {
            float dur = isSprinting ? 0.12f : 0.115f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float phase = 0f;
            float lpNoise = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = (float)i / Rate;
                float prog = t / dur;
                float freq = Mathf.Lerp(baseHz, isSprinting ? 46f : 52f, prog);
                phase += 2f * Mathf.PI * freq / Rate;
                float thump = Mathf.Sin(phase) * Mathf.Exp(-prog * (isSprinting ? 11f : 9.5f)) * (isSprinting ? 0.68f : 0.66f);

                float rawN = ProceduralAudioUtility.HashNoise(i, seed);
                lpNoise = lpNoise * (isSprinting ? 0.66f : 0.72f) + rawN * (isSprinting ? 0.34f : 0.28f);
                float scuff = lpNoise * Mathf.Exp(-prog * (isSprinting ? 15f : 13f)) * (isSprinting ? 0.44f : 0.42f);

                // Steel-deck boot tap transient (sprint sharper, walk warm & clearly audible)
                float deckPing = isSprinting
                    ? (Mathf.Sin(2f * Mathf.PI * 460f * t) * 0.22f + Mathf.Sin(2f * Mathf.PI * 1080f * t) * 0.14f)
                        * Mathf.Exp(-prog * 26f)
                    : (Mathf.Sin(2f * Mathf.PI * 340f * t) * 0.24f + Mathf.Sin(2f * Mathf.PI * 760f * t) * 0.16f)
                        * Mathf.Exp(-prog * 22f);

                data[i] = thump + scuff + deckPing;
            }
            return ProceduralAudioUtility.BuildClip(name, data, Rate, 0.003f, 0.016f, isSprinting ? 0.84f : 0.85f);
        }

        private static AudioClip BuildStaminaGaspClip()
        {
            const float dur = 0.32f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float prog = (float)i / len;
                float raw = ProceduralAudioUtility.HashNoise(i, 77u);
                lp = lp * 0.88f + raw * 0.12f;
                float breath = lp * Mathf.Sin(prog * Mathf.PI) * 0.65f;
                data[i] = breath;
            }
            return ProceduralAudioUtility.BuildClip("Player_StaminaGasp", data, Rate, 0.03f, 0.06f, 0.65f);
        }

        private static AudioClip BuildSwitchClip(string name, float f0, float f1)
        {
            const float dur = 0.045f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float prog = (float)i / len;
                float freq = Mathf.Lerp(f0, f1, Mathf.Clamp01(prog * 2f));
                phase += 2f * Mathf.PI * freq / Rate;
                float click = Mathf.Sin(phase) * Mathf.Exp(-prog * 10f) * 0.65f;
                float grit = ProceduralAudioUtility.HashNoise(i, 41u) * Mathf.Exp(-prog * 16f) * 0.18f;
                data[i] = click + grit;
            }
            return ProceduralAudioUtility.BuildClip(name, data, Rate, 0.002f, 0.008f, 0.75f);
        }

        private static AudioClip BuildHurtClip()
        {
            const float dur = 0.18f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float phase = 0f;
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float prog = (float)i / len;
                float freq = Mathf.Lerp(170f, 68f, prog);
                phase += 2f * Mathf.PI * freq / Rate;
                float raw = ProceduralAudioUtility.HashNoise(i, 91u);
                lp = lp * 0.75f + raw * 0.25f;
                data[i] = (Mathf.Sin(phase) * 0.55f + lp * 0.35f) * Mathf.Exp(-prog * 8f);
            }
            return ProceduralAudioUtility.BuildClip("Player_Hurt", data, Rate, 0.004f, 0.02f, 0.80f);
        }

        private static AudioClip BuildDownedClip()
        {
            const float dur = 0.45f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float prog = (float)i / len;
                float freq = Mathf.Lerp(150f, 44f, prog);
                phase += 2f * Mathf.PI * freq / Rate;
                float env = Mathf.Sin(prog * Mathf.PI) * Mathf.Exp(-prog * 3f);
                data[i] = (Mathf.Sin(phase) * 0.65f + ProceduralAudioUtility.SoftSquare(phase * 0.5f) * 0.25f) * env;
            }
            return ProceduralAudioUtility.BuildClip("Player_Downed", data, Rate, 0.006f, 0.04f, 0.80f);
        }

        private static AudioClip BuildHealClip()
        {
            const float dur = 0.26f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float lp = 0f;
            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float prog = (float)i / len;
                lp = lp * 0.65f + ProceduralAudioUtility.HashNoise(i, 303u) * 0.35f;
                phase += 2f * Mathf.PI * Mathf.Lerp(420f, 740f, prog) / Rate;
                data[i] = (lp * 0.35f + Mathf.Sin(phase) * 0.45f) * Mathf.Sin(prog * Mathf.PI);
            }
            return ProceduralAudioUtility.BuildClip("Player_Heal", data, Rate, 0.01f, 0.03f, 0.72f);
        }

        private static AudioClip BuildSanityPulseClip()
        {
            const float dur = 0.55f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float p1 = 0f;
            float p2 = 0f;
            for (int i = 0; i < len; i++)
            {
                float prog = (float)i / len;
                p1 += 2f * Mathf.PI * Mathf.Lerp(140f, 92f, prog) / Rate;
                p2 += 2f * Mathf.PI * 528f / Rate;
                float env = Mathf.Sin(prog * Mathf.PI) * Mathf.Exp(-prog * 2.2f);
                data[i] = (Mathf.Sin(p1) * 0.55f + Mathf.Sin(p2) * 0.20f) * env;
            }
            return ProceduralAudioUtility.BuildClip("Sanity_ThresholdPulse", data, Rate, 0.03f, 0.08f, 0.72f);
        }

        private static AudioClip BuildSanityMurmurClip()
        {
            const float dur = 0.85f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float lp = 0f;
            float lp2 = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = (float)i / Rate;
                float prog = t / dur;
                lp = lp * 0.92f + ProceduralAudioUtility.HashNoise(i, 616u) * 0.08f;
                lp2 = lp2 * 0.85f + lp * 0.15f;
                float flutter = 0.65f + 0.35f * Mathf.Sin(2f * Mathf.PI * 7.5f * t);
                float sub = Mathf.Sin(2f * Mathf.PI * 64f * t) * 0.22f;
                data[i] = (lp2 * 1.8f * flutter + sub) * Mathf.Sin(prog * Mathf.PI);
            }
            return ProceduralAudioUtility.BuildClip("Sanity_PhantomMurmur", data, Rate, 0.08f, 0.12f, 0.65f);
        }

        private static AudioClip BuildDeniedClip(string name)
        {
            const float dur = 0.14f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float p = 0f;
            for (int i = 0; i < len; i++)
            {
                float prog = (float)i / len;
                p += 2f * Mathf.PI * 135f / Rate;
                data[i] = ProceduralAudioUtility.SoftSquare(p) * (1f - prog) * 0.55f;
            }
            return ProceduralAudioUtility.BuildClip(name, data, Rate, 0.005f, 0.015f, 0.70f);
        }

        private static AudioClip BuildSweepClip(string name, float f0, float f1, float dur, float amp)
        {
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float prog = (float)i / len;
                float freq = Mathf.Lerp(f0, f1, prog);
                phase += 2f * Mathf.PI * freq / Rate;
                data[i] = Mathf.Sin(phase) * Mathf.Sin(prog * Mathf.PI) * amp;
            }
            return ProceduralAudioUtility.BuildClip(name, data, Rate, 0.005f, 0.015f, 0.80f);
        }

        private static AudioClip BuildChordClip(string name, float[] freqs, float dur, float staggerSec)
        {
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float weight = 0.72f / Mathf.Max(1, freqs.Length);
            for (int i = 0; i < len; i++)
            {
                float t = (float)i / Rate;
                float sum = 0f;
                for (int n = 0; n < freqs.Length; n++)
                {
                    float start = n * staggerSec;
                    if (t < start) continue;
                    float nt = t - start;
                    float remDur = Mathf.Max(0.05f, dur - start);
                    float env = Mathf.Sin(Mathf.Min(1f, nt / 0.025f) * Mathf.PI * 0.5f) * Mathf.Exp(-nt * (2.6f / remDur));
                    sum += Mathf.Sin(2f * Mathf.PI * freqs[n] * nt) * env * weight * 1.4f;
                }
                data[i] = sum;
            }
            return ProceduralAudioUtility.BuildClip(name, data, Rate, 0.004f, 0.04f, 0.82f);
        }

        private static AudioClip BuildReactorLeverClip()
        {
            const float dur = 0.85f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float pSweep = 0f;
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = (float)i / Rate;
                float prog = t / dur;
                float spoolFreq = Mathf.Lerp(65f, 240f, prog * prog);
                pSweep += 2f * Mathf.PI * spoolFreq / Rate;

                float clunk = t < 0.14f
                    ? Mathf.Sin(2f * Mathf.PI * 95f * t) * Mathf.Exp(-t * 28f) * 0.70f
                    : 0f;

                lp = lp * 0.84f + ProceduralAudioUtility.HashNoise(i, 991u) * 0.16f;
                float steam = lp * Mathf.Exp(-Mathf.Abs(prog - 0.3f) * 5f) * 0.40f;
                float spool = Mathf.Sin(pSweep) * Mathf.Sin(prog * Mathf.PI) * 0.55f;

                data[i] = clunk + steam + spool;
            }
            return ProceduralAudioUtility.BuildClip("Reactor_LeverActivate", data, Rate, 0.005f, 0.05f, 0.84f);
        }

        private static AudioClip BuildExplosionClip()
        {
            const float dur = 1.45f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float pSub = 0f;
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float prog = (float)i / len;
                float freq = Mathf.Lerp(95f, 28f, Mathf.Clamp01(prog * 1.6f));
                pSub += 2f * Mathf.PI * freq / Rate;

                float raw = ProceduralAudioUtility.HashNoise(i, 404u);
                lp = lp * 0.90f + raw * 0.10f;
                float blast = (Mathf.Sin(pSub) * 0.75f + lp * 1.3f) * Mathf.Exp(-prog * 3.8f);
                data[i] = blast;
            }
            return ProceduralAudioUtility.BuildClip("Reactor_MeltdownBoom", data, Rate, 0.006f, 0.12f, 0.85f);
        }

        private static AudioClip BuildDefeatClip()
        {
            const float dur = 0.95f;
            int len = Mathf.RoundToInt(Rate * dur);
            float[] data = new float[len];
            float p1 = 0f;
            float p2 = 0f;
            for (int i = 0; i < len; i++)
            {
                float prog = (float)i / len;
                p1 += 2f * Mathf.PI * Mathf.Lerp(220f, 110f, prog) / Rate;
                p2 += 2f * Mathf.PI * Mathf.Lerp(164.81f, 82.41f, prog) / Rate;
                float env = Mathf.Sin(Mathf.Min(1f, prog * 8f) * Mathf.PI * 0.5f) * Mathf.Exp(-prog * 2.4f);
                data[i] = (Mathf.Sin(p1) * 0.48f + Mathf.Sin(p2) * 0.42f) * env;
            }
            return ProceduralAudioUtility.BuildClip("Match_DefeatSting", data, Rate, 0.01f, 0.08f, 0.82f);
        }
    }
}
