using System;
using System.Collections.Generic;
using UnityEngine;
using TMPro;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Shared runtime Vietnamese-capable TMP_FontAsset resolver and lifetime guard.
    /// Prevents m_AtlasTextures MissingReferenceException across Play Mode cycles without
    /// Domain Reload and avoids duplicate per-canvas font allocations.
    /// </summary>
    public static class VietnameseUiFontUtility
    {
        private static TMP_FontAsset cachedSharedFont;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticCache()
        {
            cachedSharedFont = null;
        }

        public static bool IsValid(TMP_FontAsset font)
        {
            if (font == null) return false;
            try
            {
                if (font.material == null) return false;
                if (font.atlasTexture == null) return false;
                Texture2D[] atlases = font.atlasTextures;
                if (atlases == null || atlases.Length == 0 || atlases[0] == null) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static TMP_FontAsset GetSharedFont()
        {
            if (!IsValid(cachedSharedFont))
            {
                cachedSharedFont = CreateVietnameseFont();
            }
            else
            {
                PreserveFontResources(cachedSharedFont);
            }
            return cachedSharedFont;
        }

        /// <summary>
        /// Repairs any TMP_Text components under root whose font is missing or had its dynamic
        /// atlas texture unloaded between Play Mode sessions (when Domain Reload is disabled).
        /// </summary>
        public static void EnsureValidFonts(GameObject root)
        {
            if (root == null) return;
            TMP_FontAsset fallback = null;
            TMP_Text[] texts = root.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                TMP_Text t = texts[i];
                if (t == null) continue;
                if (!IsValid(t.font))
                {
                    if (fallback == null) fallback = GetSharedFont();
                    if (fallback != null)
                    {
                        t.font = fallback;
                    }
                }
            }
        }

        private static void PreserveFontResources(TMP_FontAsset font)
        {
            if (font == null) return;
            const HideFlags flags = HideFlags.DontSave | HideFlags.DontUnloadUnusedAsset;
            font.hideFlags = flags;
            if (font.material != null)
            {
                font.material.hideFlags = flags;
            }
            Texture2D[] atlases = font.atlasTextures;
            if (atlases != null)
            {
                for (int i = 0; i < atlases.Length; i++)
                {
                    if (atlases[i] != null)
                    {
                        atlases[i].hideFlags = flags;
                    }
                }
            }
        }

        private static TMP_FontAsset CreateVietnameseFont()
        {
            const string probeText = "AÀÁẠộờưĐƠ";
            string[] preferredFamilies = { "Segoe UI", "Arial", "Tahoma", "Helvetica Neue", "Helvetica", "Verdana" };
            var installed = new HashSet<string>(Font.GetOSInstalledFontNames(), StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < preferredFamilies.Length; i++)
            {
                string family = preferredFamilies[i];
                if (!installed.Contains(family)) continue;

                TMP_FontAsset candidate = TMP_FontAsset.CreateFontAsset(family, "Regular", 44);
                if (candidate != null && candidate.TryAddCharacters(probeText, out _))
                {
                    PreserveFontResources(candidate);
                    return candidate;
                }
                if (candidate != null) UnityEngine.Object.Destroy(candidate);
            }

            string[] osPaths = Font.GetPathsToOSFonts();
            string[] pathHints = { "segoeui.ttf", "arial.ttf", "tahoma.ttf", "helveticaneue", "sfns.ttf" };
            for (int h = 0; h < pathHints.Length; h++)
            {
                for (int p = 0; p < osPaths.Length; p++)
                {
                    string fontPath = osPaths[p];
                    if (fontPath.IndexOf(pathHints[h], StringComparison.OrdinalIgnoreCase) < 0) continue;

                    TMP_FontAsset candidate = TMP_FontAsset.CreateFontAsset(
                        fontPath, 0, 44, 5,
                        UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 1024, 1024);
                    if (candidate != null && candidate.TryAddCharacters(probeText, out _))
                    {
                        PreserveFontResources(candidate);
                        return candidate;
                    }
                    if (candidate != null) UnityEngine.Object.Destroy(candidate);
                }
            }

            return null;
        }
    }
}
