#if TLS_PERF_DIAG
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Unity.Profiling;
using UnityEngine;

namespace TheLastSignal.Core.Diagnostics.PerfDiag
{
    /// <summary>
    /// Automated per-script attribution sweep — DRIFT-CORRECTED. The earlier version was confounded by the
    /// frame-time drift (baseline climbed 49->57 ms during the run), so early-tested types looked expensive
    /// and late ones went negative. This version removes that bias three ways:
    ///   1. Baseline (nothing disabled) is re-measured repeatedly, INTERLEAVED every <see cref="BaselineEvery"/>
    ///      type-tests, and each type's cost is computed against the baseline time-INTERPOLATED to that test's
    ///      moment — so linear drift cancels out.
    ///   2. Type order is RANDOMIZED each pass.
    ///   3. Each type is tested across <see cref="PassCount"/> passes; we report mean +/- half-range and flag
    ///      any type whose effect is within measurement noise.
    /// Cost is measured as BehaviourUpdate CPU ms (ProfilerRecorder), not FPS. Start with the '0' (Digit0) key;
    /// hold still in the dense room for the whole run.
    ///
    /// Diagnostic-only, compiled solely when TLS_PERF_DIAG is defined. Not shipped.
    /// </summary>
    internal static class PerfDiagSweep
    {
        private const float SettleSeconds = 0.25f;
        private const float MeasureSeconds = 0.8f;
        private const int PassCount = 3;
        private const int BaselineEvery = 6;      // insert a baseline measurement every N type-tests
        private const double NoiseFloorMs = 0.25; // |mean| at or below this (or <= half-range) => within noise

        private static ProfilerRecorder behaviourUpdateRec;
        private static double msAccum;   // summed BehaviourUpdate ms this measure window
        private static int frameCount;

        private static readonly Dictionary<System.Type, bool> hasUpdateCache = new Dictionary<System.Type, bool>();

        private enum StepKind { Baseline, TypeTest }

        private struct Step
        {
            public StepKind Kind;
            public int TypeIndex; // valid for TypeTest
        }

        private enum Sub { Settle, Measure }

        private static List<string> typeNames;
        private static List<List<MonoBehaviour>> typeInstances;

        private static List<Step> steps;
        private static int stepIndex;
        private static Sub sub;
        private static float subElapsed;
        private static float clock;       // seconds since sweep start (unscaled)

        // Recorded samples.
        private static readonly List<(float time, double ms)> baselineSamples = new List<(float, double)>();
        private static readonly List<(int typeIdx, float time, double offMs)> typeSamples =
            new List<(int, float, double)>();

        private static bool running;

        public static bool IsRunning => running;
        public static string StatusLine { get; private set; } = "";

        public static void Start()
        {
            if (running) return;

            var all = Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            var grouped = new Dictionary<System.Type, List<MonoBehaviour>>();
            for (int i = 0; i < all.Length; i++)
            {
                MonoBehaviour mb = all[i];
                if (mb == null || !mb.isActiveAndEnabled) continue;
                System.Type t = mb.GetType();
                if (t == typeof(PerfDiagController)) continue; // never disable the harness
                if (!DeclaresUpdate(t)) continue;
                if (!grouped.TryGetValue(t, out var lst)) { lst = new List<MonoBehaviour>(); grouped[t] = lst; }
                lst.Add(mb);
            }

            typeNames = new List<string>(grouped.Count);
            typeInstances = new List<List<MonoBehaviour>>(grouped.Count);
            foreach (var kv in grouped)
            {
                typeNames.Add(kv.Key.Name);
                typeInstances.Add(kv.Value);
            }

            BuildSchedule();

            baselineSamples.Clear();
            typeSamples.Clear();
            stepIndex = 0;
            sub = Sub.Settle;
            subElapsed = 0f;
            clock = 0f;
            running = true;

            if (!behaviourUpdateRec.Valid)
                behaviourUpdateRec = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "BehaviourUpdate");
            ResetMeasure();
            EnterStep();

            float est = steps.Count * (SettleSeconds + MeasureSeconds);
            Debug.Log($"[PerfDiag sweep] START (drift-corrected) — {typeNames.Count} types x {PassCount} passes, " +
                      $"{steps.Count} steps. Hold still ~{est:F0}s.");
        }

        private static void BuildSchedule()
        {
            var rng = new System.Random();
            steps = new List<Step>(typeNames.Count * PassCount + PassCount * 8);
            for (int pass = 0; pass < PassCount; pass++)
            {
                // Randomized order of type indices for this pass.
                var order = new List<int>(typeNames.Count);
                for (int i = 0; i < typeNames.Count; i++) order.Add(i);
                for (int i = order.Count - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    (order[i], order[j]) = (order[j], order[i]);
                }

                steps.Add(new Step { Kind = StepKind.Baseline });
                for (int k = 0; k < order.Count; k++)
                {
                    steps.Add(new Step { Kind = StepKind.TypeTest, TypeIndex = order[k] });
                    if ((k + 1) % BaselineEvery == 0)
                        steps.Add(new Step { Kind = StepKind.Baseline });
                }
                steps.Add(new Step { Kind = StepKind.Baseline });
            }
        }

        // Entering a step: for a TypeTest disable the type's instances (so the Measure window sees it OFF).
        private static void EnterStep()
        {
            if (stepIndex >= steps.Count) { Finish(); return; }
            Step s = steps[stepIndex];
            if (s.Kind == StepKind.TypeTest)
            {
                var insts = typeInstances[s.TypeIndex];
                PruneNulls(insts);
                SetEnabled(insts, false);
                StatusLine = $"SWEEP {stepIndex + 1}/{steps.Count}: {typeNames[s.TypeIndex]} OFF";
            }
            else
            {
                StatusLine = $"SWEEP {stepIndex + 1}/{steps.Count}: baseline";
            }
            sub = Sub.Settle;
            subElapsed = 0f;
            ResetMeasure();
        }

        // Leaving a step: record the measured ms; for a TypeTest, re-enable instances.
        private static void ExitStep()
        {
            Step s = steps[stepIndex];
            double ms = CurrentMs();
            if (s.Kind == StepKind.TypeTest)
            {
                SetEnabled(typeInstances[s.TypeIndex], true);
                typeSamples.Add((s.TypeIndex, clock, ms));
            }
            else
            {
                baselineSamples.Add((clock, ms));
            }
            stepIndex++;
            EnterStep();
        }

        public static void Tick(float unscaledDt)
        {
            if (!running) return;
            clock += unscaledDt;
            subElapsed += unscaledDt;

            if (sub == Sub.Measure)
            {
                if (behaviourUpdateRec.Valid) msAccum += behaviourUpdateRec.LastValue / 1e6; // ns -> ms
                frameCount++;
                if (subElapsed >= MeasureSeconds) { ExitStep(); }
            }
            else // Settle
            {
                if (subElapsed >= SettleSeconds)
                {
                    sub = Sub.Measure;
                    subElapsed = 0f;
                    ResetMeasure();
                }
            }
        }

        private static void Finish()
        {
            running = false;
            StatusLine = "SWEEP done — see log";

            // Aggregate per type across passes, drift-correcting each sample against the interpolated baseline.
            var perType = new Dictionary<int, List<double>>();
            for (int i = 0; i < typeSamples.Count; i++)
            {
                var ts = typeSamples[i];
                double baseAt = InterpBaseline(ts.time);
                double delta = baseAt - ts.offMs; // ms saved when this type's Update is OFF
                if (!perType.TryGetValue(ts.typeIdx, out var lst)) { lst = new List<double>(); perType[ts.typeIdx] = lst; }
                lst.Add(delta);
            }

            var results = new List<(string name, int count, double mean, double half, int n, bool noise)>();
            foreach (var kv in perType)
            {
                var lst = kv.Value;
                double sum = 0, min = double.MaxValue, max = double.MinValue;
                for (int i = 0; i < lst.Count; i++) { sum += lst[i]; if (lst[i] < min) min = lst[i]; if (lst[i] > max) max = lst[i]; }
                double mean = sum / lst.Count;
                double half = (max - min) / 2.0;
                bool noise = System.Math.Abs(mean) <= NoiseFloorMs || System.Math.Abs(mean) <= half;
                int count = typeInstances[kv.Key].Count;
                results.Add((typeNames[kv.Key], count, mean, half, lst.Count, noise));
            }

            results.Sort((a, b) => b.mean.CompareTo(a.mean));

            double avgBaseline = 0;
            for (int i = 0; i < baselineSamples.Count; i++) avgBaseline += baselineSamples[i].ms;
            if (baselineSamples.Count > 0) avgBaseline /= baselineSamples.Count;

            var sb = new StringBuilder(4096);
            sb.AppendLine($"[PerfDiag sweep] RESULTS (drift-corrected). avg baseline BehaviourUpdate {avgBaseline:F2} ms " +
                          $"over {baselineSamples.Count} baseline samples; {PassCount} passes.");
            sb.AppendLine("  Ranked by mean ms saved when the type's Update is disabled (drift-corrected):");
            sb.AppendLine("   meanMs   +/-     passes  count  type                         flag");
            for (int i = 0; i < results.Count; i++)
            {
                var r = results[i];
                sb.AppendLine($"  {r.mean,7:F2}  {r.half,6:F2}  {r.n,5}  {r.count,5}  {r.name,-28}  {(r.noise ? "WITHIN NOISE" : "")}");
            }
            Debug.Log(sb.ToString());

            if (behaviourUpdateRec.Valid) behaviourUpdateRec.Dispose();
        }

        // Linear interpolation of baseline ms at time t from the surrounding baseline samples.
        private static double InterpBaseline(float t)
        {
            int n = baselineSamples.Count;
            if (n == 0) return 0;
            if (t <= baselineSamples[0].time) return baselineSamples[0].ms;
            if (t >= baselineSamples[n - 1].time) return baselineSamples[n - 1].ms;
            for (int i = 1; i < n; i++)
            {
                if (baselineSamples[i].time >= t)
                {
                    var a = baselineSamples[i - 1];
                    var b = baselineSamples[i];
                    double span = b.time - a.time;
                    if (span <= 0) return a.ms;
                    double f = (t - a.time) / span;
                    return a.ms + (b.ms - a.ms) * f;
                }
            }
            return baselineSamples[n - 1].ms;
        }

        private static void SetEnabled(List<MonoBehaviour> list, bool on)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i] != null) list[i].enabled = on;
        }

        private static void PruneNulls(List<MonoBehaviour> list)
        {
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i] == null) list.RemoveAt(i);
        }

        private static void ResetMeasure() { frameCount = 0; msAccum = 0; }
        private static double CurrentMs() => frameCount > 0 ? msAccum / frameCount : 0;

        private static bool DeclaresUpdate(System.Type t)
        {
            if (hasUpdateCache.TryGetValue(t, out bool c)) return c;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            bool found = false;
            System.Type cur = t;
            while (cur != null && cur != typeof(MonoBehaviour))
            {
                if (cur.GetMethod("Update", bf) != null) { found = true; break; }
                cur = cur.BaseType;
            }
            hasUpdateCache[t] = found;
            return found;
        }
    }
}
#endif
