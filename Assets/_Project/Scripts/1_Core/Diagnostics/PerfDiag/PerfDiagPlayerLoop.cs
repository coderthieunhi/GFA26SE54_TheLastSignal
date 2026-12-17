#if TLS_PERF_DIAG
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine.LowLevel;

namespace TheLastSignal.Core.Diagnostics.PerfDiag
{
    /// <summary>
    /// Phase A.1 — times each top-level PlayerLoop phase (Initialization, EarlyUpdate, FixedUpdate,
    /// PreUpdate, Update, PreLateUpdate, PostLateUpdate, TimeUpdate) plus the gap between one frame's
    /// last phase and the next frame's first phase (the present/vsync/driver boundary). Works by
    /// interleaving zero-work timestamp systems into the loop; does not touch any game subsystem.
    ///
    /// Diagnostic-only, compiled solely when TLS_PERF_DIAG is defined. Not shipped.
    /// </summary>
    internal static class PerfDiagPlayerLoop
    {
        // A distinct marker type per slot keeps PlayerLoop.SetPlayerLoop happy (no duplicate types).
        private struct S0 { }
        private struct S1 { }
        private struct S2 { }
        private struct S3 { }
        private struct S4 { }
        private struct S5 { }
        private struct S6 { }
        private struct S7 { }
        private struct S8 { }
        private struct S9 { }
        private struct S10 { }
        private struct S11 { }
        private struct S12 { }
        private struct SEnd { }

        private static readonly System.Type[] MarkerTypes =
        {
            typeof(S0), typeof(S1), typeof(S2), typeof(S3), typeof(S4), typeof(S5),
            typeof(S6), typeof(S7), typeof(S8), typeof(S9), typeof(S10), typeof(S11), typeof(S12),
        };

        private static bool installed;
        private static PlayerLoopSystem originalLoop;

        private static string[] phaseNames;
        private static long[] stamps;          // GetTimestamp() per slot, 0..phaseCount (phaseCount == end stamp)
        private static int phaseCount;

        private static double[] sumMs;          // per-phase accumulated ms over the window
        private static double[] maxMs;          // per-phase worst single-frame ms
        private static double gapSumMs;
        private static double gapMaxMs;
        private static long frames;
        private static bool havePrevFrame;

        private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

        public static void Install()
        {
            if (installed) return;

            originalLoop = PlayerLoop.GetCurrentPlayerLoop();
            PlayerLoopSystem[] top = originalLoop.subSystemList;
            phaseCount = top.Length;
            if (phaseCount > MarkerTypes.Length) phaseCount = MarkerTypes.Length;

            phaseNames = new string[phaseCount];
            stamps = new long[phaseCount + 1];
            sumMs = new double[phaseCount];
            maxMs = new double[phaseCount];

            var newList = new List<PlayerLoopSystem>(top.Length * 2 + 1);
            for (int i = 0; i < top.Length; i++)
            {
                if (i < phaseCount)
                {
                    phaseNames[i] = top[i].type != null ? top[i].type.Name : ("Phase" + i);
                    int slot = i;
                    newList.Add(new PlayerLoopSystem
                    {
                        type = MarkerTypes[slot],
                        updateDelegate = () => Stamp(slot)
                    });
                }
                newList.Add(top[i]);
            }
            newList.Add(new PlayerLoopSystem
            {
                type = typeof(SEnd),
                updateDelegate = StampEnd
            });

            PlayerLoopSystem modified = originalLoop;
            modified.subSystemList = newList.ToArray();

            try
            {
                PlayerLoop.SetPlayerLoop(modified);
                installed = true;
            }
            catch (System.Exception e)
            {
                UnityEngine.Debug.LogWarning("[PerfDiag] PlayerLoop install failed: " + e.Message);
            }
        }

        public static void Uninstall()
        {
            if (!installed) return;
            PlayerLoop.SetPlayerLoop(originalLoop);
            installed = false;
        }

        // Runs at the START of phase `slot`. Slot 0 is the first phase of the frame, so it finalizes the
        // previous frame's measurements before overwriting.
        private static void Stamp(int slot)
        {
            long now = Stopwatch.GetTimestamp();
            if (slot == 0)
            {
                if (havePrevFrame)
                {
                    for (int i = 0; i < phaseCount; i++)
                    {
                        double ms = (stamps[i + 1] - stamps[i]) * TicksToMs;
                        if (ms < 0) ms = 0;
                        sumMs[i] += ms;
                        if (ms > maxMs[i]) maxMs[i] = ms;
                    }
                    double gap = (now - stamps[phaseCount]) * TicksToMs;
                    if (gap < 0) gap = 0;
                    gapSumMs += gap;
                    if (gap > gapMaxMs) gapMaxMs = gap;
                    frames++;
                }
                havePrevFrame = true;
            }
            stamps[slot] = now;
        }

        private static void StampEnd()
        {
            stamps[phaseCount] = Stopwatch.GetTimestamp();
        }

        public static void AppendReport(System.Text.StringBuilder sb)
        {
            long f = frames;
            if (f == 0) { sb.AppendLine("PlayerLoop: (collecting)"); return; }
            sb.AppendLine($"PlayerLoop phases (avg/max ms over {f} frames):");
            for (int i = 0; i < phaseCount; i++)
            {
                sb.AppendLine($"  {phaseNames[i],-18} {sumMs[i] / f,7:F2} / {maxMs[i],7:F2}");
            }
            sb.AppendLine($"  {"<present gap>",-18} {gapSumMs / f,7:F2} / {gapMaxMs,7:F2}");
        }

        public static void AppendCsvHeader(System.Text.StringBuilder sb)
        {
            if (phaseNames == null) return;
            for (int i = 0; i < phaseCount; i++) sb.Append(",pl_").Append(phaseNames[i]);
            sb.Append(",pl_presentGap");
        }

        public static void AppendCsvRow(System.Text.StringBuilder sb)
        {
            long f = frames > 0 ? frames : 1;
            for (int i = 0; i < phaseCount; i++) sb.Append(',').Append((sumMs[i] / f).ToString("F3"));
            sb.Append(',').Append((gapSumMs / f).ToString("F3"));
        }

        public static void ResetWindow()
        {
            if (sumMs == null) return;
            for (int i = 0; i < phaseCount; i++) { sumMs[i] = 0; maxMs[i] = 0; }
            gapSumMs = 0; gapMaxMs = 0; frames = 0;
        }
    }
}
#endif
