#if TLS_PERF_DIAG
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace TheLastSignal.Core.Diagnostics.PerfDiag
{
    /// <summary>
    /// Phase A.2 — measures CPU time spent inside the Scriptable Render Pipeline per frame and per
    /// camera, using RenderPipelineManager's begin/endContextRendering and begin/endCameraRendering
    /// callbacks. These fire on the main thread around pipeline execution, so this captures the
    /// main-thread render-submission cost (URP 2D light setup, culling, batching) that script-level
    /// probes cannot see.
    ///
    /// Diagnostic-only, compiled solely when TLS_PERF_DIAG is defined. Not shipped.
    /// </summary>
    internal static class PerfDiagRender
    {
        private static bool installed;
        private static readonly Stopwatch ctxSw = new Stopwatch();
        private static readonly Dictionary<string, Stopwatch> camSw = new Dictionary<string, Stopwatch>();

        private static double ctxSumMs, ctxMaxMs;
        private static long ctxFrames;

        private static readonly Dictionary<string, double> camSumMs = new Dictionary<string, double>();
        private static readonly Dictionary<string, long> camFrames = new Dictionary<string, long>();
        private static readonly List<string> lastFrameCameras = new List<string>(8);

        public static void Install()
        {
            if (installed) return;
            RenderPipelineManager.beginContextRendering += OnBeginContext;
            RenderPipelineManager.endContextRendering += OnEndContext;
            RenderPipelineManager.beginCameraRendering += OnBeginCamera;
            RenderPipelineManager.endCameraRendering += OnEndCamera;
            installed = true;
        }

        public static void Uninstall()
        {
            if (!installed) return;
            RenderPipelineManager.beginContextRendering -= OnBeginContext;
            RenderPipelineManager.endContextRendering -= OnEndContext;
            RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
            RenderPipelineManager.endCameraRendering -= OnEndCamera;
            installed = false;
        }

        private static void OnBeginContext(ScriptableRenderContext ctx, List<Camera> cameras)
        {
            lastFrameCameras.Clear();
            ctxSw.Restart();
        }

        private static void OnEndContext(ScriptableRenderContext ctx, List<Camera> cameras)
        {
            ctxSw.Stop();
            double ms = ctxSw.Elapsed.TotalMilliseconds;
            ctxSumMs += ms;
            if (ms > ctxMaxMs) ctxMaxMs = ms;
            ctxFrames++;
        }

        private static void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
        {
            string n = cam != null ? cam.name : "<null>";
            if (!camSw.TryGetValue(n, out Stopwatch sw)) { sw = new Stopwatch(); camSw[n] = sw; }
            sw.Restart();
            if (!lastFrameCameras.Contains(n)) lastFrameCameras.Add(n);
        }

        private static void OnEndCamera(ScriptableRenderContext ctx, Camera cam)
        {
            string n = cam != null ? cam.name : "<null>";
            if (!camSw.TryGetValue(n, out Stopwatch sw)) return;
            sw.Stop();
            double ms = sw.Elapsed.TotalMilliseconds;
            camSumMs[n] = camSumMs.TryGetValue(n, out double t) ? t + ms : ms;
            camFrames[n] = camFrames.TryGetValue(n, out long c) ? c + 1 : 1;
        }

        public static void AppendReport(System.Text.StringBuilder sb)
        {
            if (ctxFrames == 0) { sb.AppendLine("SRP: (collecting)"); return; }
            sb.AppendLine($"SRP context CPU: avg {ctxSumMs / ctxFrames:F2} / max {ctxMaxMs:F2} ms  ({lastFrameCameras.Count} cams this frame)");
            foreach (KeyValuePair<string, double> kv in camSumMs)
            {
                long cf = camFrames.TryGetValue(kv.Key, out long c) ? c : 1;
                sb.AppendLine($"  cam[{kv.Key}] {kv.Value / cf:F2} ms/frame");
            }
        }

        public static void AppendCsvHeader(System.Text.StringBuilder sb)
        {
            sb.Append(",srp_ctx_ms");
        }

        public static void AppendCsvRow(System.Text.StringBuilder sb)
        {
            long f = ctxFrames > 0 ? ctxFrames : 1;
            sb.Append(',').Append((ctxSumMs / f).ToString("F3"));
        }

        public static void ResetWindow()
        {
            ctxSumMs = 0; ctxMaxMs = 0; ctxFrames = 0;
            camSumMs.Clear(); camFrames.Clear();
        }
    }
}
#endif
