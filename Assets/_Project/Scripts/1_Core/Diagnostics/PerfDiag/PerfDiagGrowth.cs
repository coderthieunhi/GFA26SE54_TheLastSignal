#if TLS_PERF_DIAG
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Unity.Profiling;
using UnityEngine;

namespace TheLastSignal.Core.Diagnostics.PerfDiag
{
    /// <summary>
    /// Step 4 drift hunter. Once every <see cref="IntervalSeconds"/> it snapshots (a) the managed heap
    /// (GC.GetTotalMemory + gen0/1/2 collection counts), (b) Unity memory-category recorders, and (c) a
    /// reflection scan of EVERY enabled Update-bearing MonoBehaviour's collection fields (List/array/Dictionary
    /// element counts) grouped by Type.Field. It logs the biggest ABSOLUTE sizes and, crucially, the biggest
    /// GROWTH since the previous snapshot. The frame-time drift (49->57 ms with a flat object count) means a
    /// collection inside existing objects is growing every frame and being iterated in Update — this names it.
    ///
    /// Diagnostic-only, compiled solely when TLS_PERF_DIAG is defined. Not shipped. Read-only: it never
    /// mutates game state (no gameplay/netcode/physics change).
    /// </summary>
    internal static class PerfDiagGrowth
    {
        private const float IntervalSeconds = 2f;
        private const int TopN = 15;

        private static float elapsed;
        private static bool installed;
        private static int snapshotIndex;

        private static ProfilerRecorder gcReserved;
        private static ProfilerRecorder systemUsed;
        private static ProfilerRecorder textureMem;

        // Per-type cached collection fields.
        private static readonly Dictionary<System.Type, FieldInfo[]> fieldCache =
            new Dictionary<System.Type, FieldInfo[]>();
        // Previous snapshot sizes keyed by "Type.Field" for delta computation.
        private static readonly Dictionary<string, long> prevSizes = new Dictionary<string, long>();
        private static long prevHeap;

        public static void Install()
        {
            if (installed) return;
            gcReserved = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Reserved Memory");
            systemUsed = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "System Used Memory");
            textureMem = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "Texture Memory");
            installed = true;
        }

        public static void Uninstall()
        {
            if (gcReserved.Valid) gcReserved.Dispose();
            if (systemUsed.Valid) systemUsed.Dispose();
            if (textureMem.Valid) textureMem.Dispose();
            fieldCache.Clear();
            prevSizes.Clear();
            installed = false;
        }

        // Call once per frame; it self-gates to IntervalSeconds.
        public static void Tick(float unscaledDt)
        {
            elapsed += unscaledDt;
            if (elapsed < IntervalSeconds) return;
            elapsed = 0f;
            Snapshot();
        }

        private static void Snapshot()
        {
            snapshotIndex++;

            long heap = System.GC.GetTotalMemory(false);
            long heapDelta = heap - prevHeap;
            prevHeap = heap;

            var sb = new StringBuilder(4096);
            sb.AppendLine($"[PerfDiag growth] #{snapshotIndex} @ {Time.realtimeSinceStartup:F0}s");
            sb.AppendLine($"  managedHeap {heap / 1048576.0:F2} MB (delta {heapDelta / 1024.0:+0.0;-0.0} KB)  " +
                          $"gcCount g0={System.GC.CollectionCount(0)} g1={System.GC.CollectionCount(1)} g2={System.GC.CollectionCount(2)}");
            if (gcReserved.Valid || systemUsed.Valid || textureMem.Valid)
                sb.AppendLine($"  gcReserved {Mb(gcReserved)} MB  systemUsed {Mb(systemUsed)} MB  texture {Mb(textureMem)} MB");

            // Collection-field scan over enabled Update-bearing components.
            var all = Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            var sizes = new Dictionary<string, long>(256);
            for (int i = 0; i < all.Length; i++)
            {
                MonoBehaviour mb = all[i];
                if (mb == null || !mb.isActiveAndEnabled) continue;
                System.Type t = mb.GetType();
                FieldInfo[] fields = GetCollectionFields(t);
                if (fields.Length == 0) continue;
                for (int f = 0; f < fields.Length; f++)
                {
                    long count = SafeCount(fields[f], mb);
                    if (count < 0) continue;
                    string key = t.Name + "." + fields[f].Name;
                    sizes.TryGetValue(key, out long acc);
                    sizes[key] = acc + count;
                }
            }

            // Biggest growth since last snapshot (the drift signature).
            var growth = new List<(string key, long now, long delta)>();
            foreach (var kv in sizes)
            {
                prevSizes.TryGetValue(kv.Key, out long prev);
                growth.Add((kv.Key, kv.Value, kv.Value - prev));
            }
            prevSizes.Clear();
            foreach (var kv in sizes) prevSizes[kv.Key] = kv.Value;

            growth.Sort((a, b) => b.delta.CompareTo(a.delta));
            sb.AppendLine("  Collection fields GROWING most since last snapshot (summed element count across instances):");
            int shownG = 0;
            for (int i = 0; i < growth.Count && shownG < TopN; i++)
            {
                if (growth[i].delta <= 0) break;
                sb.AppendLine($"    +{growth[i].delta,-7} -> {growth[i].now,-8}  {growth[i].key}");
                shownG++;
            }
            if (shownG == 0) sb.AppendLine("    (none grew — drift is not in a scanned managed collection; check heap/texture trend)");

            growth.Sort((a, b) => b.now.CompareTo(a.now));
            sb.AppendLine("  Largest collection fields (absolute):");
            for (int i = 0; i < growth.Count && i < 8; i++)
                sb.AppendLine($"    {growth[i].now,-8}  {growth[i].key}");

            Debug.Log(sb.ToString());
        }

        private static string Mb(ProfilerRecorder r) => r.Valid ? (r.LastValue / 1048576.0).ToString("F1") : "n/a";

        private static long SafeCount(FieldInfo fi, object owner)
        {
            try
            {
                object v = fi.GetValue(owner);
                if (v == null) return 0;
                if (v is System.Array arr) return arr.Length;
                if (v is ICollection col) return col.Count;
                PropertyInfo cp = v.GetType().GetProperty("Count");
                if (cp != null && cp.PropertyType == typeof(int)) return (int)cp.GetValue(v, null);
                return -1;
            }
            catch { return -1; }
        }

        private static FieldInfo[] GetCollectionFields(System.Type t)
        {
            if (fieldCache.TryGetValue(t, out var cached)) return cached;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var list = new List<FieldInfo>();
            System.Type cur = t;
            while (cur != null && cur != typeof(MonoBehaviour) && cur != typeof(Object))
            {
                FieldInfo[] fs = cur.GetFields(bf);
                for (int i = 0; i < fs.Length; i++)
                {
                    System.Type ft = fs[i].FieldType;
                    if (ft.IsArray ||
                        typeof(ICollection).IsAssignableFrom(ft) ||
                        (ft.IsGenericType && ft.GetProperty("Count") != null))
                    {
                        // Skip Unity-serialized primitive-ish arrays? Keep all — counts are cheap and we want the leak.
                        list.Add(fs[i]);
                    }
                }
                cur = cur.BaseType;
            }
            var arrOut = list.ToArray();
            fieldCache[t] = arrOut;
            return arrOut;
        }
    }
}
#endif
