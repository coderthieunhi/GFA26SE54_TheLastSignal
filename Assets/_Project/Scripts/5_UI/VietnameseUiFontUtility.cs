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
        private static Texture2D cachedWhiteTex;
        private static Sprite cachedWhiteSprite;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticCache()
        {
            cachedSharedFont = null;
            cachedWhiteSprite = null;
            cachedWhiteTex = null;
        }

        /// <summary>
        /// Returns a shared 4x4 white Sprite so procedurally-built Image.Type.Filled bars
        /// respect fillAmount properly (Unity ignores fillAmount when Image.sprite is null).
        /// </summary>
        public static Sprite GetSolidWhiteSprite()
        {
            if (cachedWhiteSprite != null)
            {
                return cachedWhiteSprite;
            }

            const HideFlags flags = HideFlags.DontSave | HideFlags.DontUnloadUnusedAsset;
            cachedWhiteTex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            cachedWhiteTex.hideFlags = flags;
            Color32 white = new Color32(255, 255, 255, 255);
            Color32[] pixels = new Color32[16];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = white;
            cachedWhiteTex.SetPixels32(pixels);
            cachedWhiteTex.Apply();

            cachedWhiteSprite = Sprite.Create(cachedWhiteTex, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f));
            cachedWhiteSprite.hideFlags = flags;
            return cachedWhiteSprite;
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
        /// Repairs any TMP_Text components under root whose font is missing, unloaded, or lacks glyphs
        /// for non-ASCII / Vietnamese text currently assigned to it.
        /// </summary>
        public static void EnsureValidFonts(GameObject root)
        {
            if (root == null) return;
            TMP_FontAsset fallback = null;
            bool preferShared = !TheLastSignal.Core.GameLocalization.IsEnglish;
            TMP_Text[] texts = root.GetComponentsInChildren<TMP_Text>(true);
            for (int i = 0; i < texts.Length; i++)
            {
                TMP_Text t = texts[i];
                if (t == null) continue;
                bool needsShared = !IsValid(t.font) ||
                                   t.font.name.IndexOf("LiberationSans", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!needsShared && (preferShared || ContainsNonAscii(t.text)))
                {
                    if (fallback == null) fallback = GetSharedFont();
                    if (fallback != null && t.font != fallback)
                    {
                        needsShared = true;
                    }
                }

                if (needsShared)
                {
                    if (fallback == null) fallback = GetSharedFont();
                    if (fallback != null)
                    {
                        t.font = fallback;
                    }
                }
            }
        }

        private static bool ContainsNonAscii(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] > 127) return true;
            }
            return false;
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
            const string probeText = "AÀÁẠĂẮẶÂẤẬĐEÈÉẸÊẾỆIÌÍỊOÒÓỌÔỐỘƠỚỢUÙÚỤƯỨỰYỲÝỴaàáạăắặâấậđeèéẹêếệiìíịoòóọôốộơớợuùúụưứựyỳýỵ";
            string[] preferredFamilies = { "Segoe UI", "Arial", "Tahoma", "Helvetica Neue", "Helvetica", "SF Pro", "Noto Sans", "Verdana" };
            var installed = new HashSet<string>(Font.GetOSInstalledFontNames(), StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < preferredFamilies.Length; i++)
            {
                string family = preferredFamilies[i];
                if (!installed.Contains(family)) continue;

                TMP_FontAsset candidate = TMP_FontAsset.CreateFontAsset(family, "Regular", 44);
                if (candidate != null && candidate.TryAddCharacters(probeText, out _))
                {
                    AttachFallbackFonts(candidate);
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
                        AttachFallbackFonts(candidate);
                        PreserveFontResources(candidate);
                        return candidate;
                    }
                    if (candidate != null) UnityEngine.Object.Destroy(candidate);
                }
            }

            return null;
        }

        private static void AttachFallbackFonts(TMP_FontAsset font)
        {
            if (font == null) return;
            TMP_FontAsset defaultFont = TMP_Settings.defaultFontAsset;
            if (defaultFont == null || defaultFont == font) return;

            if (font.fallbackFontAssetTable == null)
            {
                font.fallbackFontAssetTable = new List<TMP_FontAsset>();
            }
            if (!font.fallbackFontAssetTable.Contains(defaultFont))
            {
                font.fallbackFontAssetTable.Add(defaultFont);
            }
        }
    }
}
