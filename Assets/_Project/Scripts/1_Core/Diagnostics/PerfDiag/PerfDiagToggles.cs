#if TLS_PERF_DIAG
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.Tilemaps;

namespace TheLastSignal.Core.Diagnostics.PerfDiag
{
    /// <summary>
    /// Phase B — decisive, cheap control runs. Each key toggles one subsystem off/on at runtime so the
    /// operator can read the FPS delta after ~10s. Whichever toggle produces the largest FPS jump is
    /// the dominant cost. F11 restores everything.
    ///
    /// Diagnostic-only, compiled solely when TLS_PERF_DIAG is defined. Not shipped.
    /// </summary>
    internal static class PerfDiagToggles
    {
        public static bool LightsOff;
        public static bool ExtraCamsOff;
        public static bool CanvasesOff;
        public static bool PostFxOff;
        public static bool AnimatorsOff;
        public static bool ParticlesOff;
        public static bool LoggingOff;
        public static bool SpritesOff;
        public static bool VSyncOff;

        private static int savedVSync = -999;
        private static int savedTargetFps = -999;

        public static void ToggleLights()
        {
            LightsOff = !LightsOff;
            foreach (var l in Object.FindObjectsByType<Light2D>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (l != null) l.enabled = !LightsOff;
            Log("Light2D", LightsOff);
        }

        public static void ToggleExtraCams()
        {
            ExtraCamsOff = !ExtraCamsOff;
            Camera main = Camera.main;
            foreach (var c in Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (c != null && c != main) c.enabled = !ExtraCamsOff;
            Log("ExtraCameras", ExtraCamsOff);
        }

        public static void ToggleCanvases()
        {
            CanvasesOff = !CanvasesOff;
            foreach (var c in Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (c != null) c.enabled = !CanvasesOff;
            Log("Canvas", CanvasesOff);
        }

        public static void TogglePostFx()
        {
            PostFxOff = !PostFxOff;
            foreach (var c in Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (c == null) continue;
                var data = c.GetComponent<UniversalAdditionalCameraData>();
                if (data != null) data.renderPostProcessing = !PostFxOff;
                c.allowMSAA = !PostFxOff;
            }
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp != null) urp.msaaSampleCount = PostFxOff ? 1 : 1; // project already MSAA=1; left explicit
            Log("PostFX/MSAA", PostFxOff);
        }

        public static void ToggleAnimators()
        {
            AnimatorsOff = !AnimatorsOff;
            foreach (var a in Object.FindObjectsByType<Animator>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (a != null) a.enabled = !AnimatorsOff;
            Log("Animator", AnimatorsOff);
        }

        public static void ToggleParticles()
        {
            ParticlesOff = !ParticlesOff;
            foreach (var p in Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (p == null) continue;
                var r = p.GetComponent<ParticleSystemRenderer>();
                if (r != null) r.enabled = !ParticlesOff;
                if (ParticlesOff) p.Pause(true); else p.Play(true);
            }
            Log("ParticleSystem", ParticlesOff);
        }

        public static void ToggleLogging()
        {
            LoggingOff = !LoggingOff;
            Debug.unityLogger.logEnabled = !LoggingOff;
            Log("Logging", LoggingOff);
        }

        public static void ToggleSprites()
        {
            SpritesOff = !SpritesOff;
            foreach (var s in Object.FindObjectsByType<SpriteRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (s != null) s.enabled = !SpritesOff;
            foreach (var t in Object.FindObjectsByType<TilemapRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (t != null) t.enabled = !SpritesOff;
            Log("Sprites/Tilemaps", SpritesOff);
        }

        public static void ToggleVSync()
        {
            VSyncOff = !VSyncOff;
            if (VSyncOff)
            {
                savedVSync = QualitySettings.vSyncCount;
                savedTargetFps = Application.targetFrameRate;
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = -1;
            }
            else
            {
                if (savedVSync != -999) QualitySettings.vSyncCount = savedVSync;
                if (savedTargetFps != -999) Application.targetFrameRate = savedTargetFps;
            }
            Log("VSync", VSyncOff);
        }

        public static void ResetAll()
        {
            if (LightsOff) ToggleLights();
            if (ExtraCamsOff) ToggleExtraCams();
            if (CanvasesOff) ToggleCanvases();
            if (PostFxOff) TogglePostFx();
            if (AnimatorsOff) ToggleAnimators();
            if (ParticlesOff) ToggleParticles();
            if (LoggingOff) ToggleLogging();
            if (SpritesOff) ToggleSprites();
            if (VSyncOff) ToggleVSync();
            Debug.Log("[PerfDiag] Reset all toggles ON.");
        }

        public static string StateLine()
        {
            return $"OFF: L1:{B(LightsOff)} Cam2:{B(ExtraCamsOff)} UI3:{B(CanvasesOff)} Fx4:{B(PostFxOff)} " +
                   $"Anim5:{B(AnimatorsOff)} Part6:{B(ParticlesOff)} Log7:{B(LoggingOff)} Spr8:{B(SpritesOff)} VSync9:{B(VSyncOff)}";
        }

        private static string B(bool off) => off ? "X" : "-";

        private static void Log(string what, bool off)
        {
            Debug.Log($"[PerfDiag] {what} {(off ? "DISABLED" : "ENABLED")}");
        }
    }
}
#endif
