using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace TheLastSignal.Systems.Lighting
{
    /// <summary>
    /// Shared View-layer helper ensuring runtime-created Light2D components match authored
    /// scene lights (explicitly excluding OverheadUI so icons/labels never tint) and optionally
    /// enabling Fast Normal Maps for crisp pixel-art relief on hero/strobe lights.
    /// </summary>
    public static class RuntimeLight2DUtility
    {
        private static int[] cachedGameplayLayerIds;
        private static readonly FieldInfo FieldNormalMapQuality =
            typeof(Light2D).GetField("m_NormalMapQuality", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FieldNormalMapDistance =
            typeof(Light2D).GetField("m_NormalMapDistance", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FieldUseNormalMap =
            typeof(Light2D).GetField("m_UseNormalMap", BindingFlags.Instance | BindingFlags.NonPublic);

        public static int[] GetGameplaySortingLayerIds()
        {
            if (cachedGameplayLayerIds != null) return cachedGameplayLayerIds;

            SortingLayer[] all = SortingLayer.layers;
            var ids = new List<int>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                if (string.Equals(all[i].name, "OverheadUI", StringComparison.Ordinal))
                {
                    continue;
                }
                ids.Add(all[i].id);
            }

            cachedGameplayLayerIds = ids.ToArray();
            return cachedGameplayLayerIds;
        }

        public static void ConfigureGameplaySortingLayers(Light2D light)
        {
            if (light == null) return;
            light.targetSortingLayers = GetGameplaySortingLayerIds();
        }

        public static void EnableFastNormalMaps(Light2D light, float distance = 0.85f)
        {
            if (light == null) return;
            if (FieldNormalMapQuality != null)
            {
                FieldNormalMapQuality.SetValue(light, Light2D.NormalMapQuality.Fast);
            }
            if (FieldNormalMapDistance != null)
            {
                FieldNormalMapDistance.SetValue(light, distance);
            }
            if (FieldUseNormalMap != null)
            {
                FieldUseNormalMap.SetValue(light, true);
            }
        }
    }
}
