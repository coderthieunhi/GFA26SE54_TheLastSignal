#if TLS_PERF_DIAG
using System.Collections.Generic;
using Unity.Profiling;

namespace TheLastSignal.Core.Diagnostics.PerfDiag
{
    /// <summary>
    /// Phase A.4 — samples a curated set of built-in Unity profiler markers each frame (Development
    /// Build only) and reports avg ms per frame. Marker names that do not exist on this platform are
    /// silently skipped (ProfilerRecorder.Valid == false). This is what reveals whether the missing
    /// frame time is real work (Camera.Render, Canvas, Animators, Particles) or waiting
    /// (Gfx.WaitForPresentOnGfxThread, WaitForTargetFPS).
    ///
    /// Diagnostic-only, compiled solely when TLS_PERF_DIAG is defined. Not shipped.
    /// </summary>
    internal static class PerfDiagMarkers
    {
        private struct Tracked
        {
            public string Name;
            public ProfilerRecorder Recorder;
            public bool IsMemory;       // report bytes instead of ms
            public double SumValue;     // ms, or bytes
            public double MaxValue;
        }

        private static readonly (ProfilerCategory cat, string name, bool mem)[] Candidates =
        {
            // Waiting (the key BUSY-vs-WAIT discriminators)
            (ProfilerCategory.Internal, "WaitForTargetFPS", false),
            (ProfilerCategory.Render,   "Gfx.WaitForPresentOnGfxThread", false),
            (ProfilerCategory.Render,   "Gfx.PresentFrame", false),
            (ProfilerCategory.Render,   "Gfx.WaitForGfxCommandsFromMainThread", false),
            (ProfilerCategory.Internal, "Gfx.WaitForRenderThread", false),
            // Update-phase breakdown: Update() methods vs coroutines vs Timeline
            (ProfilerCategory.Scripts,  "BehaviourUpdate", false),
            (ProfilerCategory.Scripts,  "ScriptRunBehaviourUpdate", false),
            (ProfilerCategory.Scripts,  "ScriptRunDelayedDynamicFrameRate", false),
            (ProfilerCategory.Scripts,  "DelayedCallManager.Update", false),
            (ProfilerCategory.Internal, "DirectorUpdate", false),
            (ProfilerCategory.Scripts,  "FixedBehaviourUpdate", false),
            (ProfilerCategory.Scripts,  "LateBehaviourUpdate", false),
            // Real render work
            (ProfilerCategory.Render,   "Camera.Render", false),
            (ProfilerCategory.Render,   "RenderLoop.Draw", false),
            (ProfilerCategory.Render,   "Shadows.Draw", false),
            // UI
            (ProfilerCategory.Gui,      "Canvas.SendWillRenderCanvases", false),
            (ProfilerCategory.Render,   "UGUI.Rendering.UpdateBatches", false),
            (ProfilerCategory.Gui,      "PlayerUpdateCanvases", false),
            // Animation / particles / physics
            (ProfilerCategory.Animation,"Animators.Update", false),
            (ProfilerCategory.Particles,"ParticleSystem.Update", false),
            (ProfilerCategory.Physics,  "Physics2D.Simulate", false),
            // Allocation pressure (bytes)
            (ProfilerCategory.Memory,   "GC.Alloc", true),
        };

        private static readonly List<Tracked> tracked = new List<Tracked>();
        private static long frames;
        private static bool installed;

        public static void Install()
        {
            if (installed) return;
            for (int i = 0; i < Candidates.Length; i++)
            {
                var r = ProfilerRecorder.StartNew(Candidates[i].cat, Candidates[i].name);
                tracked.Add(new Tracked { Name = Candidates[i].name, Recorder = r, IsMemory = Candidates[i].mem });
            }
            installed = true;
        }

        public static void Uninstall()
        {
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].Recorder.Valid) tracked[i].Recorder.Dispose();
            }
            tracked.Clear();
            installed = false;
        }

        // Call once per frame.
        public static void Sample()
        {
            for (int i = 0; i < tracked.Count; i++)
            {
                Tracked t = tracked[i];
                if (!t.Recorder.Valid) { tracked[i] = t; continue; }

                long raw = t.Recorder.LastValue;
                double val = t.IsMemory ? raw : raw / 1e6; // ns -> ms
                t.SumValue += val;
                if (val > t.MaxValue) t.MaxValue = val;
                tracked[i] = t;
            }
            frames++;
        }

        public static void AppendReport(System.Text.StringBuilder sb)
        {
            long f = frames > 0 ? frames : 1;
            sb.AppendLine("Profiler markers (avg/max per frame; invalid markers hidden):");
            bool any = false;
            for (int i = 0; i < tracked.Count; i++)
            {
                Tracked t = tracked[i];
                if (!t.Recorder.Valid) continue;
                any = true;
                if (t.IsMemory)
                    sb.AppendLine($"  {t.Name,-38} {t.SumValue / f / 1024.0,8:F1} / {t.MaxValue / 1024.0,8:F1} KB");
                else
                    sb.AppendLine($"  {t.Name,-38} {t.SumValue / f,7:F2} / {t.MaxValue,7:F2} ms");
            }
            if (!any) sb.AppendLine("  (no valid markers — is this a Development Build?)");
        }

        public static void ResetWindow()
        {
            for (int i = 0; i < tracked.Count; i++)
            {
                Tracked t = tracked[i];
                t.SumValue = 0; t.MaxValue = 0;
                tracked[i] = t;
            }
            frames = 0;
        }
    }
}
#endif
