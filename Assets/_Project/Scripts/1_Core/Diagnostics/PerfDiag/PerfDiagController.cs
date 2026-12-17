#if TLS_PERF_DIAG
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using TheLastSignal.Core.Bootstrap;

namespace TheLastSignal.Core.Diagnostics.PerfDiag
{
    /// <summary>
    /// Phase A/B diagnostic harness. Attributes the real frame cost (PlayerLoop phases, SRP render
    /// CPU, FrameTimingManager BUSY/WAIT split, profiler markers), writes a CSV once per second to
    /// Application.persistentDataPath, shows an F10-toggle overlay, and exposes the F1-F11 control
    /// toggles. Entirely absent from normal builds (gated on TLS_PERF_DIAG); bootstraps itself so no
    /// scene wiring is needed. Does not alter gameplay/netcode/physics.
    /// </summary>
    public sealed class PerfDiagController : MonoBehaviour
    {
        private const float WindowSeconds = 60f;
        private const float CsvIntervalSeconds = 1f;

        private readonly List<float> frameTimes = new List<float>(8192);
        private float windowElapsed;
        private float csvElapsed;

        private readonly FrameTiming[] ftBuffer = new FrameTiming[1];
        private double ftCpuSum, ftCpuMainSum, ftCpuRenderSum, ftPresentWaitSum, ftGpuSum;
        private int ftSamples;

        private string overlayText = "PerfDiag: collecting...";
        private bool overlayVisible = true;

        private System.IO.StreamWriter csv;
        private bool csvHeaderWritten;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            if (Application.isBatchMode) return;
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;
            if (FindAnyObjectByType<PerfDiagController>() != null) return;

            PerfDiagPlayerLoop.Install();
            PerfDiagRender.Install();
            PerfDiagMarkers.Install();
            PerfDiagGrowth.Install();

            var go = new GameObject("PerfDiagController (TLS_PERF_DIAG)");
            DontDestroyOnLoad(go);
            go.AddComponent<PerfDiagController>();

            Debug.Log("[PerfDiag] Harness active. F10 overlay, F1-F9 toggles, F11 reset. CSV at " +
                      Application.persistentDataPath);
        }

        private void Update()
        {
            HandleInput();

            PerfDiagMarkers.Sample();
            PerfDiagGrowth.Tick(Time.unscaledDeltaTime);

            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, ftBuffer) > 0)
            {
                FrameTiming t = ftBuffer[0];
                ftCpuSum += t.cpuFrameTime;
                ftCpuMainSum += t.cpuMainThreadFrameTime;
                ftCpuRenderSum += t.cpuRenderThreadFrameTime;
                ftPresentWaitSum += t.cpuMainThreadPresentWaitTime;
                ftGpuSum += t.gpuFrameTime;
                ftSamples++;
            }

            float dt = Time.unscaledDeltaTime;
            frameTimes.Add(dt);
            windowElapsed += dt;
            csvElapsed += dt;

            // Each CSV row / overlay refresh is a clean snapshot of the LAST SECOND only (accumulators
            // reset below), so the time trend is truthful rather than a smeared cumulative average.
            if (csvElapsed >= CsvIntervalSeconds)
            {
                csvElapsed = 0f;
                WriteCsvRow();
                RefreshOverlay();

                reportCounter++;
                if (reportCounter >= 8)
                {
                    reportCounter = 0;
                    Debug.Log("[PerfDiag] ~1s snapshot:\n" + BuildReport());
                }

                frameTimes.Clear();
                ftCpuSum = ftCpuMainSum = ftCpuRenderSum = ftPresentWaitSum = ftGpuSum = 0;
                ftSamples = 0;
                PerfDiagPlayerLoop.ResetWindow();
                PerfDiagRender.ResetWindow();
                PerfDiagMarkers.ResetWindow();
            }
        }

        private int reportCounter;

        private void HandleInput()
        {
            var k = Keyboard.current;
            if (k == null) return;

            if (k.f1Key.wasPressedThisFrame) PerfDiagToggles.ToggleLights();
            if (k.f2Key.wasPressedThisFrame) PerfDiagToggles.ToggleExtraCams();
            if (k.f3Key.wasPressedThisFrame) PerfDiagToggles.ToggleCanvases();
            if (k.f4Key.wasPressedThisFrame) PerfDiagToggles.TogglePostFx();
            if (k.f5Key.wasPressedThisFrame) PerfDiagToggles.ToggleAnimators();
            if (k.f6Key.wasPressedThisFrame) PerfDiagToggles.ToggleParticles();
            if (k.f7Key.wasPressedThisFrame) PerfDiagToggles.ToggleLogging();
            if (k.f8Key.wasPressedThisFrame) PerfDiagToggles.ToggleSprites();
            if (k.f9Key.wasPressedThisFrame) PerfDiagToggles.ToggleVSync();
            if (k.f10Key.wasPressedThisFrame) overlayVisible = !overlayVisible;
            if (k.f11Key.wasPressedThisFrame) PerfDiagToggles.ResetAll();
            if (k.f12Key.wasPressedThisFrame) PerfDiagCensus.Dump();
            if (k.digit0Key.wasPressedThisFrame) PerfDiagSweep.Start();

            PerfDiagSweep.Tick(Time.unscaledDeltaTime);
        }

        private float ComputeAvgFps()
        {
            if (frameTimes.Count == 0) return 0f;
            float total = 0f;
            for (int i = 0; i < frameTimes.Count; i++) total += frameTimes[i];
            return total > 0f ? frameTimes.Count / total : 0f;
        }

        private float ComputeOnePercentLowFps()
        {
            if (frameTimes.Count == 0) return 0f;
            var sorted = new List<float>(frameTimes);
            sorted.Sort();
            int n = Mathf.Max(1, Mathf.CeilToInt(sorted.Count * 0.01f));
            float worst = 0f;
            for (int i = sorted.Count - n; i < sorted.Count; i++) worst += sorted[i];
            return worst > 0f ? n / worst : 0f;
        }

        private string BuildReport()
        {
            var sb = new StringBuilder(2048);
            float avg = ComputeAvgFps();
            float low = ComputeOnePercentLowFps();
            sb.AppendLine($"FPS avg={avg:F1}  1%low={low:F1}  (frames={frameTimes.Count})");

            if (ftSamples > 0)
            {
                double main = ftCpuMainSum / ftSamples;
                double wait = ftPresentWaitSum / ftSamples;
                double busy = main - wait;
                string verdict = wait > busy ? "WAITING (present/vsync-bound)" : "BUSY (cpu-bound)";
                sb.AppendLine($"FrameTiming avg ms: cpuFrame={ftCpuSum / ftSamples:F2} cpuMain={main:F2} " +
                              $"(busy={busy:F2} presentWait={wait:F2}) cpuRender={ftCpuRenderSum / ftSamples:F2} " +
                              $"gpu={ftGpuSum / ftSamples:F2}  => MAIN THREAD {verdict}");
            }
            else
            {
                sb.AppendLine("FrameTiming: no data (enableFrameTimingStats off, or API unsupported)");
            }

            PerfDiagPlayerLoop.AppendReport(sb);
            PerfDiagRender.AppendReport(sb);
            PerfDiagMarkers.AppendReport(sb);
            return sb.ToString();
        }

        private void RefreshOverlay()
        {
            var sb = new StringBuilder(1024);
            sb.AppendLine($"[PerfDiag]  FPS {ComputeAvgFps():F1}  1%low {ComputeOnePercentLowFps():F1}");
            if (ftSamples > 0)
            {
                double main = ftCpuMainSum / ftSamples;
                double wait = ftPresentWaitSum / ftSamples;
                double busy = main - wait;
                sb.AppendLine($"cpuMain {main:F1}ms (busy {busy:F1} / wait {wait:F1})  gpu {ftGpuSum / ftSamples:F1}ms");
                sb.AppendLine(wait > busy ? ">> MAIN THREAD WAITING (present/vsync)" : ">> MAIN THREAD BUSY (cpu)");
            }
            if (PerfDiagSweep.IsRunning) sb.AppendLine(PerfDiagSweep.StatusLine);
            sb.Append(PerfDiagToggles.StateLine());
            overlayText = sb.ToString();
        }

        private void WriteCsvRow()
        {
            try
            {
                if (csv == null)
                {
                    string path = System.IO.Path.Combine(
                        Application.persistentDataPath,
                        $"perfdiag_{System.DateTime.Now:yyyyMMdd_HHmmss}.csv");
                    csv = new System.IO.StreamWriter(path, false);
                }

                if (!csvHeaderWritten)
                {
                    var h = new StringBuilder();
                    h.Append("t,fps_avg,fps_1low,ft_cpuFrame,ft_cpuMain,ft_presentWait,ft_cpuRender,ft_gpu");
                    PerfDiagPlayerLoop.AppendCsvHeader(h);
                    PerfDiagRender.AppendCsvHeader(h);
                    csv.WriteLine(h.ToString());
                    csvHeaderWritten = true;
                }

                var row = new StringBuilder();
                row.Append(Time.realtimeSinceStartup.ToString("F1"));
                row.Append(',').Append(ComputeAvgFps().ToString("F1"));
                row.Append(',').Append(ComputeOnePercentLowFps().ToString("F1"));
                double s = ftSamples > 0 ? ftSamples : 1;
                row.Append(',').Append((ftCpuSum / s).ToString("F2"));
                row.Append(',').Append((ftCpuMainSum / s).ToString("F2"));
                row.Append(',').Append((ftPresentWaitSum / s).ToString("F2"));
                row.Append(',').Append((ftCpuRenderSum / s).ToString("F2"));
                row.Append(',').Append((ftGpuSum / s).ToString("F2"));
                PerfDiagPlayerLoop.AppendCsvRow(row);
                PerfDiagRender.AppendCsvRow(row);
                csv.WriteLine(row.ToString());
                csv.Flush();
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[PerfDiag] CSV write failed: " + e.Message);
            }
        }

        private static Texture2D backgroundTex;

        private void OnGUI()
        {
            if (!overlayVisible) return;

            if (backgroundTex == null)
            {
                backgroundTex = new Texture2D(1, 1);
                backgroundTex.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.85f));
                backgroundTex.Apply();
            }

            var rect = new Rect(8, 8, 760, 128);
            GUI.DrawTexture(rect, backgroundTex);

            var style = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                fontStyle = FontStyle.Bold,
                normal = { textColor = Color.yellow },
                alignment = TextAnchor.UpperLeft,
                wordWrap = false
            };
            GUI.Label(new Rect(rect.x + 6, rect.y + 4, rect.width - 12, rect.height - 8), overlayText, style);
        }

        private void OnDestroy()
        {
            PerfDiagPlayerLoop.Uninstall();
            PerfDiagRender.Uninstall();
            PerfDiagMarkers.Uninstall();
            PerfDiagGrowth.Uninstall();
            if (csv != null) { csv.Flush(); csv.Dispose(); csv = null; }
        }
    }
}
#endif
