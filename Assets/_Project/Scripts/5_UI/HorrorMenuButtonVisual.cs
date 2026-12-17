using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Drives smooth, restrained survival-horror state transitions on Main Menu buttons with
    /// clearly distinct Idle, Hovered, Selected, Pressed, and Disabled visual states.
    /// </summary>
    public class HorrorMenuButtonVisual : MonoBehaviour,
        IPointerEnterHandler, IPointerExitHandler,
        IPointerDownHandler, IPointerUpHandler,
        ISelectHandler, IDeselectHandler
    {
        private Button button;
        private Image basePlate;
        private Image hoverSweep;
        private Image leftBar;
        private Image topHairline;
        private Image bottomHairline;
        private Image rightHairline;
        private Image pointerDiamond;
        private Image[] bracketImages;
        private RectTransform slideContainer;
        private TextMeshProUGUI titleText;
        private TextMeshProUGUI subtitleText;
        private TextMeshProUGUI indexText;
        private TextMeshProUGUI rightTagText;

        private Color idlePlateColor;
        private Color selectedPlateColor;
        private Color hoverPlateColor;
        private Color idleBarColor;
        private Color selectedBarColor;
        private Color hoverBarColor;
        private Color idleBorderColor;
        private Color selectedBorderColor;
        private Color hoverBorderColor;
        private Color idleBracketColor;
        private Color selectedBracketColor;
        private Color idleTitleColor;
        private Color activeTitleColor;
        private Color idleSubColor;
        private Color activeSubColor;
        private Color idleIndexColor;
        private Color selectedIndexColor;
        private Color idleRightTagColor;
        private Color activeRightTagColor;

        private float idleBarWidth;
        private float activeBarWidth;
        private float idleBarHeight;
        private float activeBarHeight;
        private float slideDistance = 8f;
        private bool isSecondaryRow;

        private bool isHovered;
        private bool isSelected;
        private bool isPressed;
        private float selectBlend;
        private float hoverBlend;
        private float pressBlend;
        private float disabledBlend;
        private float flickerTimer;
        private Vector2 baseSlidePos;
        private bool configured;

        private static event System.Action<HorrorMenuButtonVisual> AnyButtonSelected;

        public void Configure(
            Button btn,
            Image basePlateImg,
            Image hoverSweepImg,
            Image leftBarImg,
            Image topHairlineImg,
            Image bottomHairlineImg,
            Image rightHairlineImg,
            Image pointerDiamondImg,
            Image[] cornerBrackets,
            RectTransform slideTarget,
            TextMeshProUGUI titleLbl,
            TextMeshProUGUI subtitleLbl,
            TextMeshProUGUI indexLbl,
            TextMeshProUGUI rightTagLbl,
            Color plateIdle,
            Color plateSelected,
            Color plateHover,
            Color barIdle,
            Color barSelected,
            Color barHover,
            Color borderIdle,
            Color borderSelected,
            Color borderHover,
            Color bracketIdle,
            Color bracketSelected,
            Color titleIdle,
            Color titleActive,
            Color subIdle,
            Color subActive,
            bool secondaryRow,
            float barIdleWidth,
            float barActiveWidth,
            float barIdleHeight = 0f,
            float barActiveHeight = 0f,
            float contentSlideDistance = 8f)
        {
            button = btn;
            basePlate = basePlateImg;
            hoverSweep = hoverSweepImg;
            leftBar = leftBarImg;
            topHairline = topHairlineImg;
            bottomHairline = bottomHairlineImg;
            rightHairline = rightHairlineImg;
            pointerDiamond = pointerDiamondImg;
            bracketImages = cornerBrackets;
            slideContainer = slideTarget;
            titleText = titleLbl;
            subtitleText = subtitleLbl;
            indexText = indexLbl;
            rightTagText = rightTagLbl;

            idlePlateColor = plateIdle;
            selectedPlateColor = plateSelected;
            hoverPlateColor = plateHover;
            idleBarColor = barIdle;
            selectedBarColor = barSelected;
            hoverBarColor = barHover;
            idleBorderColor = borderIdle;
            selectedBorderColor = borderSelected;
            hoverBorderColor = borderHover;
            idleBracketColor = bracketIdle;
            selectedBracketColor = bracketSelected;
            idleTitleColor = titleIdle;
            activeTitleColor = titleActive;
            idleSubColor = subIdle;
            activeSubColor = subActive;
            idleIndexColor = new Color(barIdle.r, barIdle.g, barIdle.b, secondaryRow ? 0.72f : 0.88f);
            selectedIndexColor = Color.Lerp(barSelected, Color.white, 0.42f);
            idleRightTagColor = new Color(subIdle.r, subIdle.g, subIdle.b, 0.80f);
            activeRightTagColor = Color.Lerp(barSelected, Color.white, 0.56f);

            isSecondaryRow = secondaryRow;
            idleBarWidth = barIdleWidth;
            activeBarWidth = barActiveWidth;
            idleBarHeight = barIdleHeight;
            activeBarHeight = barActiveHeight;
            slideDistance = contentSlideDistance;

            if (slideContainer != null)
            {
                baseSlidePos = slideContainer.anchoredPosition;
            }

            if (button != null)
            {
                button.transition = Selectable.Transition.None;
            }

            configured = true;
            VietnameseUiFontUtility.EnsureValidFonts(gameObject);
            ApplyVisuals(0f, 0f, 0f, 0f, 1f, 0f);
        }

        public void SetBarIdleColor(Color newBarIdle)
        {
            idleBarColor = newBarIdle;
            idleIndexColor = new Color(newBarIdle.r, newBarIdle.g, newBarIdle.b, isSecondaryRow ? 0.72f : 0.88f);
            if (configured && leftBar != null && !isHovered && !isSelected)
            {
                leftBar.color = newBarIdle;
            }
        }

        public void SetDynamicAccentTheme(
            Color barIdle,
            Color plateHover,
            Color barHover,
            Color borderIdle,
            Color borderHover,
            Color bracketSelected)
        {
            idleBarColor = barIdle;
            hoverPlateColor = plateHover;
            hoverBarColor = barHover;
            idleBorderColor = borderIdle;
            hoverBorderColor = borderHover;
            selectedBracketColor = bracketSelected;
            idleIndexColor = new Color(barIdle.r, barIdle.g, barIdle.b, isSecondaryRow ? 0.72f : 0.88f);
            if (configured)
            {
                ApplyVisuals(selectBlend, hoverBlend, pressBlend, disabledBlend, 1f, 0f);
            }
        }

        private void OnEnable()
        {
            AnyButtonSelected += HandleOtherButtonSelected;
            isHovered = false;
            isSelected = false;
            isPressed = false;
            selectBlend = 0f;
            hoverBlend = 0f;
            pressBlend = 0f;
            disabledBlend = (button != null && !button.interactable) ? 1f : 0f;
            flickerTimer = 0f;
            if (configured)
            {
                ApplyVisuals(0f, 0f, 0f, disabledBlend, 1f, 0f);
            }
        }

        private void OnDisable()
        {
            AnyButtonSelected -= HandleOtherButtonSelected;
            isHovered = false;
            isSelected = false;
            isPressed = false;
            selectBlend = 0f;
            hoverBlend = 0f;
            pressBlend = 0f;
            disabledBlend = 0f;
            flickerTimer = 0f;
            if (configured)
            {
                ApplyVisuals(0f, 0f, 0f, 0f, 1f, 0f);
            }
        }

        private void HandleOtherButtonSelected(HorrorMenuButtonVisual other)
        {
            if (other != this)
            {
                isHovered = false;
                isPressed = false;
            }
        }

        private void Update()
        {
            if (!configured) return;

            bool interactable = button == null || button.interactable;
            float dt = Time.unscaledDeltaTime;

            float targetSel = (interactable && isSelected) ? 1f : 0f;
            float targetHov = (interactable && isHovered && !isSelected) ? 1f : 0f;
            float targetPress = (interactable && isPressed) ? 1f : 0f;
            float targetDis = interactable ? 0f : 1f;

            selectBlend = Mathf.MoveTowards(selectBlend, targetSel, dt * (targetSel > selectBlend ? 13f : 9f));
            hoverBlend = Mathf.MoveTowards(hoverBlend, targetHov, dt * (targetHov > hoverBlend ? 15f : 10f));
            pressBlend = Mathf.MoveTowards(pressBlend, targetPress, dt * 20f);
            disabledBlend = Mathf.MoveTowards(disabledBlend, targetDis, dt * 10f);

            float flickerMul = 1f;
            float jitterX = 0f;
            if (flickerTimer > 0f && interactable)
            {
                flickerTimer = Mathf.Max(0f, flickerTimer - dt);
                float p = flickerTimer / 0.08f;
                float pulse = Mathf.Sin(p * Mathf.PI * 4f);
                flickerMul = pulse < 0f ? 0.72f : 1.0f;
                jitterX = pulse < 0f ? -0.9f : 0.6f;
            }

            ApplyVisuals(selectBlend, hoverBlend, pressBlend, disabledBlend, flickerMul, jitterX);
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            isHovered = true;
            if (button == null || button.interactable)
            {
                flickerTimer = 0.06f;
            }
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            isHovered = false;
            isPressed = false;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            if (button != null && !button.interactable) return;
            isPressed = true;
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            isPressed = false;
        }

        public void OnSelect(BaseEventData eventData)
        {
            AnyButtonSelected?.Invoke(this);
            isSelected = true;
            if (button == null || button.interactable)
            {
                flickerTimer = 0.08f;
            }
        }

        public void OnDeselect(BaseEventData eventData)
        {
            isSelected = false;
            isPressed = false;
        }

        private void ApplyVisuals(float s, float h, float p, float d, float flickerMul, float jitterX)
        {
            float es = s * s * (3f - 2f * s);
            float eh = h * h * (3f - 2f * h);
            float activeAny = Mathf.Clamp01(es + eh * 0.75f);

            // 1. Subtle background plate highlight (restrained crimson tint on Selected, cool graphite sheen on Hover)
            if (basePlate != null)
            {
                Color c = Color.Lerp(idlePlateColor, hoverPlateColor, eh);
                c = Color.Lerp(c, selectedPlateColor, es);
                if (p > 0.001f)
                {
                    c = Color.Lerp(c, new Color(c.r * 0.58f, c.g * 0.58f, c.b * 0.58f, Mathf.Min(0.95f, c.a + 0.14f)), p);
                }
                if (d > 0.001f)
                {
                    c = Color.Lerp(c, new Color(0.025f, 0.030f, 0.038f, 0.36f), d);
                }
                basePlate.color = c;
            }

            // 2. Restrained directional sweep (never flooding the button in saturated red)
            if (hoverSweep != null)
            {
                Color selTint = new Color(selectedBarColor.r * 0.42f, selectedBarColor.g * 0.14f, selectedBarColor.b * 0.16f, 0f);
                Color hovTint = new Color(hoverBarColor.r * 0.28f, hoverBarColor.g * 0.36f, hoverBarColor.b * 0.44f, 0f);
                Color sweepCol = Color.Lerp(hovTint, selTint, es);
                float maxAlpha = es > eh
                    ? (isSecondaryRow ? 0.22f : 0.26f)
                    : (isSecondaryRow ? 0.16f : 0.20f);
                sweepCol.a = maxAlpha * Mathf.Max(es, eh) * flickerMul * (1f - d);
                hoverSweep.color = sweepCol;
            }

            // 3. Left indicator bar (brighter & wider on Selected, crisp steel highlight on Hover, dim gray on Disabled)
            if (leftBar != null)
            {
                Color bc = Color.Lerp(idleBarColor, hoverBarColor, eh);
                bc = Color.Lerp(bc, selectedBarColor, es);
                if (p > 0.001f) bc = Color.Lerp(bc, Color.white, p * 0.35f);
                if (d > 0.001f) bc = Color.Lerp(bc, new Color(0.32f, 0.36f, 0.42f, 0.30f), d);
                bc.a *= Mathf.Lerp(1f, flickerMul, es);
                leftBar.color = bc;

                RectTransform barRt = leftBar.rectTransform;
                Vector2 sd = barRt.sizeDelta;
                float barT = Mathf.Clamp01(es + eh * 0.55f);
                sd.x = Mathf.Lerp(idleBarWidth, activeBarWidth, barT);
                if (idleBarHeight > 0f && activeBarHeight > 0f)
                {
                    sd.y = Mathf.Lerp(idleBarHeight, activeBarHeight, barT);
                }
                barRt.sizeDelta = sd;
            }

            // 4. Perimeter borders (bright emergency crimson border on Selected, cool silver-steel rim on Hover)
            Color borderCol = Color.Lerp(idleBorderColor, hoverBorderColor, eh);
            borderCol = Color.Lerp(borderCol, selectedBorderColor, es);
            if (p > 0.001f) borderCol = Color.Lerp(borderCol, Color.white, p * 0.25f);
            if (d > 0.001f) borderCol = Color.Lerp(borderCol, new Color(0.28f, 0.32f, 0.38f, 0.14f), d);
            borderCol.a *= Mathf.Lerp(1f, flickerMul, es);

            if (topHairline != null) topHairline.color = borderCol;
            if (bottomHairline != null) bottomHairline.color = borderCol;
            if (rightHairline != null) rightHairline.color = new Color(borderCol.r, borderCol.g, borderCol.b, borderCol.a * 0.65f);

            // 5. Corner brackets
            if (bracketImages != null)
            {
                Color brCol = Color.Lerp(idleBracketColor, hoverBorderColor, eh);
                brCol = Color.Lerp(brCol, selectedBracketColor, es);
                if (d > 0.001f) brCol = Color.Lerp(brCol, new Color(0.30f, 0.34f, 0.40f, 0.14f), d);
                brCol.a *= Mathf.Lerp(1f, flickerMul, es);
                for (int i = 0; i < bracketImages.Length; i++)
                {
                    if (bracketImages[i] != null) bracketImages[i].color = brCol;
                }
            }

            // 6. Selected lock-on diamond (visible strictly for Selected, subtle ghost hint on Hover)
            if (pointerDiamond != null)
            {
                Color pc = Color.Lerp(hoverBarColor, selectedBarColor, es);
                pc = Color.Lerp(pc, Color.white, 0.24f);
                pc.a = Mathf.Clamp01(es + eh * 0.22f) * flickerMul * (1f - d);
                pointerDiamond.color = pc;
                float scale = Mathf.Lerp(0.40f, 1.0f, es + eh * 0.35f);
                pointerDiamond.rectTransform.localScale = new Vector3(scale, scale, 1f);
            }

            // 7. Smooth content slide (Selected +8px, Hover +5px, Press -2px dip)
            if (slideContainer != null)
            {
                float slideTarget = es > eh ? slideDistance * es : (slideDistance * 0.62f) * eh;
                float offsetX = slideTarget - (2.2f * p) + jitterX;
                slideContainer.anchoredPosition = new Vector2(baseSlidePos.x + offsetX, baseSlidePos.y);
            }

            if (titleText != null)
            {
                Color tc = Color.Lerp(idleTitleColor, activeTitleColor, activeAny);
                if (p > 0.001f) tc = Color.Lerp(tc, new Color(0.82f, 0.85f, 0.89f, 1f), p * 0.45f);
                if (d > 0.001f) tc = Color.Lerp(tc, new Color(0.42f, 0.46f, 0.52f, 0.48f), d);
                titleText.color = tc;
            }

            if (subtitleText != null)
            {
                Color sc = Color.Lerp(idleSubColor, activeSubColor, activeAny);
                if (d > 0.001f) sc = Color.Lerp(sc, new Color(0.36f, 0.40f, 0.46f, 0.42f), d);
                subtitleText.color = sc;
            }

            if (indexText != null)
            {
                Color ic = Color.Lerp(idleIndexColor, Color.Lerp(hoverBarColor, Color.white, 0.2f), eh);
                ic = Color.Lerp(ic, selectedIndexColor, es);
                if (d > 0.001f) ic = Color.Lerp(ic, new Color(0.38f, 0.42f, 0.48f, 0.40f), d);
                indexText.color = ic;
            }

            if (rightTagText != null)
            {
                Color rc = Color.Lerp(idleRightTagColor, Color.Lerp(hoverBarColor, Color.white, 0.35f), eh);
                rc = Color.Lerp(rc, activeRightTagColor, es);
                if (d > 0.001f) rc = Color.Lerp(rc, new Color(0.35f, 0.39f, 0.45f, 0.35f), d);
                rightTagText.color = rc;
            }
        }
    }
}
