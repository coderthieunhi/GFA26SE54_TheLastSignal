using UnityEngine;
using UnityEngine.UI;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Shared USS Aethelwulf dark sci-fi horror visual tokens and procedural 9-slice chrome
    /// (chamfered tactical cards, beveled pill controls, hairline borders, and sleek slider capsules).
    /// </summary>
    public static class SciFiUiTheme
    {
        public static readonly Color PanelBgDark = new Color(0.024f, 0.029f, 0.045f, 0.96f);
        public static readonly Color SubCardBgDark = new Color(0.040f, 0.049f, 0.074f, 0.94f);
        public static readonly Color HudCardBg = new Color(0.025f, 0.034f, 0.054f, 0.89f);
        public static readonly Color InputBg = new Color(0.017f, 0.022f, 0.034f, 1f);
        public static readonly Color TrackBg = new Color(0.052f, 0.068f, 0.102f, 0.96f);

        public static readonly Color BorderCrimson = new Color(0.86f, 0.24f, 0.26f, 0.62f);
        public static readonly Color BorderCyan = new Color(0.20f, 0.72f, 0.92f, 0.48f);
        public static readonly Color BorderSubtle = new Color(0.32f, 0.40f, 0.52f, 0.36f);

        public static readonly Color AccentCrimson = new Color(0.92f, 0.28f, 0.30f, 1f);
        public static readonly Color AccentCyan = new Color(0.24f, 0.78f, 0.96f, 1f);
        public static readonly Color AccentAmber = new Color(0.96f, 0.72f, 0.22f, 1f);

        public static readonly Color TextPrimary = new Color(0.94f, 0.96f, 0.99f, 1f);
        public static readonly Color TextSecondary = new Color(0.76f, 0.82f, 0.90f, 1f);
        public static readonly Color TextMuted = new Color(0.60f, 0.68f, 0.78f, 1f);

        // Restrained tactical emerald-teal (avoids harsh neon #2ECC71 on dark corridors)
        public static readonly Color HealthyBarColor = new Color(0.16f, 0.72f, 0.52f, 1f);
        public static readonly Color WarningBarColor = new Color(0.92f, 0.62f, 0.14f, 1f);
        public static readonly Color CriticalBarColor = new Color(0.90f, 0.28f, 0.24f, 1f);
        public static readonly Color SanityBarColor = new Color(0.22f, 0.74f, 0.96f, 1f);
        public static readonly Color StaminaBarColor = new Color(0.88f, 0.66f, 0.18f, 1f);

        public static readonly Color ButtonNeutral = new Color(0.082f, 0.105f, 0.158f, 1f);
        public static readonly Color ButtonTeal = new Color(0.075f, 0.41f, 0.46f, 1f);
        public static readonly Color ButtonSteel = new Color(0.115f, 0.23f, 0.38f, 1f);
        public static readonly Color ButtonAmber = new Color(0.31f, 0.19f, 0.10f, 1f);
        public static readonly Color ButtonCrimson = new Color(0.49f, 0.10f, 0.13f, 1f);

        private static Texture2D chamferPanelTex;
        private static Sprite chamferPanelSprite;
        private static Texture2D chamferBorderTex;
        private static Sprite chamferBorderSprite;

        private static Texture2D pillPanelTex;
        private static Sprite pillPanelSprite;
        private static Texture2D pillBorderTex;
        private static Sprite pillBorderSprite;

        private static Texture2D capsuleTex;
        private static Sprite capsuleSprite;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCaches()
        {
            chamferPanelTex = null;
            chamferPanelSprite = null;
            chamferBorderTex = null;
            chamferBorderSprite = null;
            pillPanelTex = null;
            pillPanelSprite = null;
            pillBorderTex = null;
            pillBorderSprite = null;
            capsuleTex = null;
            capsuleSprite = null;
        }

        public static Sprite GetChamferedPanelSprite()
        {
            if (chamferPanelSprite != null) return chamferPanelSprite;
            BuildChamferSprites();
            return chamferPanelSprite;
        }

        public static Sprite GetChamferedBorderSprite()
        {
            if (chamferBorderSprite != null) return chamferBorderSprite;
            BuildChamferSprites();
            return chamferBorderSprite;
        }

        public static Sprite GetBeveledPillSprite()
        {
            if (pillPanelSprite != null) return pillPanelSprite;
            BuildPillSprites();
            return pillPanelSprite;
        }

        public static Sprite GetBeveledPillBorderSprite()
        {
            if (pillBorderSprite != null) return pillBorderSprite;
            BuildPillSprites();
            return pillBorderSprite;
        }

        public static Sprite GetCapsuleSprite()
        {
            if (capsuleSprite != null) return capsuleSprite;
            const int size = 32;
            const HideFlags flags = HideFlags.DontSave | HideFlags.DontUnloadUnusedAsset;
            capsuleTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = flags
            };

            const float r = 7.5f;
            float cx = (size - 1) * 0.5f;
            float bx = cx - r;
            float by = cx - r;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float qx = Mathf.Max(Mathf.Abs(x - cx) - bx, 0f);
                    float qy = Mathf.Max(Mathf.Abs(y - cx) - by, 0f);
                    float d = Mathf.Sqrt(qx * qx + qy * qy) - r;
                    float alpha = Mathf.Clamp01(0.5f - d);
                    capsuleTex.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }
            capsuleTex.Apply();

            capsuleSprite = Sprite.Create(capsuleTex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect, new Vector4(10f, 10f, 10f, 10f));
            capsuleSprite.hideFlags = flags;
            return capsuleSprite;
        }

        /// <summary>
        /// Styles a panel/card with 9-sliced chamfered corners, a clean AA border overlay (no Unity Outline artifacts),
        /// and an optional top tactical accent bar. Safe to call repeatedly on the same GameObject.
        /// </summary>
        public static void ApplyChamferedCard(GameObject card, Color bgColor, Color borderColor, float topBarHeight = 2.5f, Color? topBarColor = null)
        {
            if (card == null) return;

            Outline legacyOutline = card.GetComponent<Outline>();
            if (legacyOutline != null) Object.Destroy(legacyOutline);

            if (card.TryGetComponent(out Image bg))
            {
                bg.sprite = GetChamferedPanelSprite();
                bg.type = Image.Type.Sliced;
                bg.fillCenter = true;
                bg.color = bgColor;
            }

            ApplyBorderChild(card.transform, "__SciFiBorder", GetChamferedBorderSprite(), borderColor);

            if (topBarHeight > 0.1f)
            {
                ApplyTopBarChild(card.transform, "__SciFiTopBar", topBarHeight, topBarColor ?? new Color(borderColor.r, borderColor.g, borderColor.b, 0.92f));
            }
        }

        /// <summary>
        /// Styles a smaller interactive control (button, tab pill, input box, bar track) with subtle beveled corners
        /// and a crisp 1px border overlay.
        /// </summary>
        public static void ApplyBeveledControl(GameObject control, Color bgColor, Color borderColor, bool preserveImageColorWhite = false)
        {
            if (control == null) return;

            Outline legacyOutline = control.GetComponent<Outline>();
            if (legacyOutline != null) Object.Destroy(legacyOutline);

            if (control.TryGetComponent(out Image bg))
            {
                bg.sprite = GetBeveledPillSprite();
                bg.type = Image.Type.Sliced;
                bg.fillCenter = true;
                bg.color = preserveImageColorWhite ? Color.white : bgColor;
            }

            if (borderColor.a > 0.01f)
            {
                ApplyBorderChild(control.transform, "__SciFiBorder", GetBeveledPillBorderSprite(), borderColor);
            }
        }

        public static void UpdateBorderColor(GameObject target, Color borderColor)
        {
            if (target == null) return;
            Transform child = target.transform.Find("__SciFiBorder");
            if (child != null && child.TryGetComponent(out Image img))
            {
                img.color = borderColor;
            }
            else if (target.TryGetComponent(out Outline legacy))
            {
                legacy.effectColor = borderColor;
            }
        }

        public static void StyleSlider(Slider slider, Color trackColor, Color fillColor, Color accentBorder)
        {
            if (slider == null) return;

            Transform bgTf = slider.transform.Find("Background");
            if (bgTf != null && bgTf.TryGetComponent(out Image bgImg))
            {
                bgImg.sprite = GetCapsuleSprite();
                bgImg.type = Image.Type.Sliced;
                bgImg.color = trackColor;
                ApplyBorderChild(bgTf, "__SciFiBorder", GetBeveledPillBorderSprite(), BorderSubtle);
            }

            if (slider.fillRect != null && slider.fillRect.TryGetComponent(out Image fillImg))
            {
                fillImg.sprite = GetCapsuleSprite();
                fillImg.type = Image.Type.Sliced;
                fillImg.color = fillColor;
            }

            if (slider.handleRect != null)
            {
                slider.handleRect.sizeDelta = new Vector2(14f, 22f);
                if (slider.handleRect.TryGetComponent(out Image handleImg))
                {
                    handleImg.sprite = GetCapsuleSprite();
                    handleImg.type = Image.Type.Sliced;
                    handleImg.color = new Color(0.92f, 0.96f, 1.0f, 1f);
                }
                ApplyBorderChild(slider.handleRect, "__SciFiBorder", GetBeveledPillBorderSprite(), accentBorder);
            }
        }

        private static void ApplyBorderChild(Transform parent, string name, Sprite borderSprite, Color borderColor)
        {
            Transform existing = parent.Find(name);
            GameObject go;
            if (existing != null)
            {
                go = existing.gameObject;
            }
            else
            {
                go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                go.transform.SetParent(parent, false);
            }

            LayoutElement le = go.GetComponent<LayoutElement>();
            if (le == null) le = go.AddComponent<LayoutElement>();
            le.ignoreLayout = true;

            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            Image img = go.GetComponent<Image>();
            if (img == null) img = go.AddComponent<Image>();
            img.sprite = borderSprite;
            img.type = Image.Type.Sliced;
            img.fillCenter = true;
            img.color = borderColor;
            img.raycastTarget = false;
        }

        private static void ApplyTopBarChild(Transform parent, string name, float height, Color color)
        {
            Transform existing = parent.Find(name);
            GameObject go;
            if (existing != null)
            {
                go = existing.gameObject;
            }
            else
            {
                go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(LayoutElement));
                go.transform.SetParent(parent, false);
            }

            LayoutElement le = go.GetComponent<LayoutElement>();
            if (le == null) le = go.AddComponent<LayoutElement>();
            le.ignoreLayout = true;

            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = Vector2.zero;
            rt.offsetMin = new Vector2(10f, -height);
            rt.offsetMax = new Vector2(-5f, 0f);

            Image img = go.GetComponent<Image>();
            if (img == null) img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
        }

        private static void BuildChamferSprites()
        {
            const int size = 64;
            const HideFlags flags = HideFlags.DontSave | HideFlags.DontUnloadUnusedAsset;

            chamferPanelTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = flags
            };
            chamferBorderTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = flags
            };

            const float majorChamfer = 7.5f;
            const float minorChamfer = 2.5f;
            const float borderThickness = 1.35f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float left = x - 0.5f;
                    float right = (size - 1.5f) - x;
                    float bot = y - 0.5f;
                    float top = (size - 1.5f) - y;

                    float dTL = (left + top - majorChamfer) * 0.70710678f;
                    float dBR = (right + bot - majorChamfer) * 0.70710678f;
                    float dTR = (right + top - minorChamfer) * 0.70710678f;
                    float dBL = (left + bot - minorChamfer) * 0.70710678f;

                    float sdf = Mathf.Min(
                        Mathf.Min(Mathf.Min(left, right), Mathf.Min(top, bot)),
                        Mathf.Min(Mathf.Min(dTL, dBR), Mathf.Min(dTR, dBL)));

                    float fillAlpha = Mathf.Clamp01(sdf + 0.5f);
                    float innerAlpha = Mathf.Clamp01(sdf - borderThickness + 0.5f);
                    float borderAlpha = Mathf.Clamp01(fillAlpha - innerAlpha);

                    chamferPanelTex.SetPixel(x, y, new Color(1f, 1f, 1f, fillAlpha));
                    chamferBorderTex.SetPixel(x, y, new Color(1f, 1f, 1f, borderAlpha));
                }
            }

            chamferPanelTex.Apply();
            chamferBorderTex.Apply();

            Vector4 sliceBorder = new Vector4(16f, 16f, 16f, 16f);
            chamferPanelSprite = Sprite.Create(chamferPanelTex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect, sliceBorder);
            chamferPanelSprite.hideFlags = flags;
            chamferBorderSprite = Sprite.Create(chamferBorderTex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect, sliceBorder);
            chamferBorderSprite.hideFlags = flags;
        }

        private static void BuildPillSprites()
        {
            const int size = 40;
            const HideFlags flags = HideFlags.DontSave | HideFlags.DontUnloadUnusedAsset;

            pillPanelTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = flags
            };
            pillBorderTex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = flags
            };

            const float chamfer = 4.0f;
            const float borderThickness = 1.25f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float left = x - 0.5f;
                    float right = (size - 1.5f) - x;
                    float bot = y - 0.5f;
                    float top = (size - 1.5f) - y;

                    float dTL = (left + top - chamfer) * 0.70710678f;
                    float dBR = (right + bot - chamfer) * 0.70710678f;
                    float dTR = (right + top - chamfer) * 0.70710678f;
                    float dBL = (left + bot - chamfer) * 0.70710678f;

                    float sdf = Mathf.Min(
                        Mathf.Min(Mathf.Min(left, right), Mathf.Min(top, bot)),
                        Mathf.Min(Mathf.Min(dTL, dBR), Mathf.Min(dTR, dBL)));

                    float fillAlpha = Mathf.Clamp01(sdf + 0.5f);
                    float innerAlpha = Mathf.Clamp01(sdf - borderThickness + 0.5f);
                    float borderAlpha = Mathf.Clamp01(fillAlpha - innerAlpha);

                    pillPanelTex.SetPixel(x, y, new Color(1f, 1f, 1f, fillAlpha));
                    pillBorderTex.SetPixel(x, y, new Color(1f, 1f, 1f, borderAlpha));
                }
            }

            pillPanelTex.Apply();
            pillBorderTex.Apply();

            Vector4 sliceBorder = new Vector4(10f, 10f, 10f, 10f);
            pillPanelSprite = Sprite.Create(pillPanelTex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect, sliceBorder);
            pillPanelSprite.hideFlags = flags;
            pillBorderSprite = Sprite.Create(pillBorderTex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0u, SpriteMeshType.FullRect, sliceBorder);
            pillBorderSprite.hideFlags = flags;
        }
    }
}
