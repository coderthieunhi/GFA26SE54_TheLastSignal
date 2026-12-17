#if TLS_PERF_DIAG
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace TheLastSignal.Core.Diagnostics.PerfDiag
{
    /// <summary>
    /// F12 — one-shot census of live MonoBehaviours grouped by type, sorted by instance count, flagging
    /// which types declare Update/LateUpdate/FixedUpdate (the per-object methods that fill the PlayerLoop
    /// Update phase). Pressing it early vs late in a match shows whether a type is accumulating. This is
    /// how we name which script owns the ~30ms Update-phase cost.
    ///
    /// Diagnostic-only, compiled solely when TLS_PERF_DIAG is defined. Not shipped.
    /// </summary>
    internal static class PerfDiagCensus
    {
        private struct Entry
        {
            public string Type;
            public int Count;
            public int Enabled;
            public bool HasUpdate;
            public bool HasLateUpdate;
            public bool HasFixedUpdate;
        }

        private static readonly Dictionary<System.Type, (bool u, bool l, bool f)> loopCache =
            new Dictionary<System.Type, (bool, bool, bool)>();

        public static void Dump()
        {
            var all = Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None);

            var byType = new Dictionary<System.Type, Entry>(256);
            int totalEnabledWithUpdate = 0;

            for (int i = 0; i < all.Length; i++)
            {
                MonoBehaviour mb = all[i];
                if (mb == null) continue;
                System.Type t = mb.GetType();

                if (!byType.TryGetValue(t, out Entry e))
                {
                    var loops = GetLoops(t);
                    e = new Entry
                    {
                        Type = t.Name,
                        HasUpdate = loops.u,
                        HasLateUpdate = loops.l,
                        HasFixedUpdate = loops.f
                    };
                }
                e.Count++;
                bool active = mb.isActiveAndEnabled;
                if (active) e.Enabled++;
                if (active && e.HasUpdate) totalEnabledWithUpdate++;
                byType[t] = e;
            }

            var list = new List<Entry>(byType.Values);
            list.Sort((a, b) =>
            {
                int ua = a.HasUpdate ? a.Enabled : 0;
                int ub = b.HasUpdate ? b.Enabled : 0;
                if (ub != ua) return ub.CompareTo(ua);
                return b.Count.CompareTo(a.Count);
            });

            var sb = new StringBuilder(4096);
            sb.AppendLine($"[PerfDiag census] {all.Length} MonoBehaviours total; " +
                          $"{totalEnabledWithUpdate} enabled instances declare Update().");
            sb.AppendLine("  enabled/total  U L F  type   (sorted by enabled-with-Update)");
            int shown = 0;
            for (int i = 0; i < list.Count && shown < 35; i++)
            {
                Entry e = list[i];
                sb.AppendLine($"  {e.Enabled,5}/{e.Count,-5}  {(e.HasUpdate ? 'U' : '-')} " +
                              $"{(e.HasLateUpdate ? 'L' : '-')} {(e.HasFixedUpdate ? 'F' : '-')}  {e.Type}");
                shown++;
            }
            Debug.Log(sb.ToString());
        }

        private static (bool u, bool l, bool f) GetLoops(System.Type t)
        {
            if (loopCache.TryGetValue(t, out var cached)) return cached;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            bool u = false, l = false, f = false;
            System.Type cur = t;
            while (cur != null && cur != typeof(MonoBehaviour))
            {
                if (!u && cur.GetMethod("Update", bf) != null) u = true;
                if (!l && cur.GetMethod("LateUpdate", bf) != null) l = true;
                if (!f && cur.GetMethod("FixedUpdate", bf) != null) f = true;
                cur = cur.BaseType;
            }
            var r = (u, l, f);
            loopCache[t] = r;
            return r;
        }
    }
}
#endif
