using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using TMPro;
using TheLastSignal.Core;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.UI
{
    /// <summary>
    /// Top-right Tactical Station Minimap & Objective Directional Compass.
    /// Helps players orient themselves across USS Aethelwulf's dark decks and evacuate during Meltdown.
    /// Toggleable with [M].
    /// </summary>
    public class TacticalMinimapHUD : MonoBehaviour
    {
        private struct MapNode
        {
            public string Label;
            public Vector2 WorldPos;
            public Vector2 RoomSize;
            public Color Tint;
        }

        private const float WorldMinX = -22f;
        private const float WorldMaxX = 22f;
        private const float WorldMinY = -67f;
        private const float WorldMaxY = 45f;

        private static readonly MapNode[] SchematicRooms =
        {
            new MapNode { Label = "CREW", WorldPos = new Vector2(0f, 39.5f), RoomSize = new Vector2(36f, 22f), Tint = new Color(0.14f, 0.24f, 0.36f, 0.85f) },
            new MapNode { Label = "MEDBAY", WorldPos = new Vector2(-14.5f, 25.5f), RoomSize = new Vector2(32f, 22f), Tint = new Color(0.12f, 0.28f, 0.36f, 0.85f) },
            new MapNode { Label = "NODE A", WorldPos = new Vector2(0f, 28.0f), RoomSize = new Vector2(24f, 18f), Tint = new Color(0.18f, 0.30f, 0.42f, 0.9f) },
            new MapNode { Label = "ALPHA", WorldPos = new Vector2(14.5f, 28.0f), RoomSize = new Vector2(30f, 20f), Tint = new Color(0.14f, 0.24f, 0.36f, 0.85f) },
            new MapNode { Label = "LỐI RA", WorldPos = new Vector2(-16.25f, 13.0f), RoomSize = new Vector2(32f, 20f), Tint = new Color(0.10f, 0.42f, 0.30f, 0.9f) },
            new MapNode { Label = "AIRLOCK", WorldPos = new Vector2(0f, 13.0f), RoomSize = new Vector2(24f, 20f), Tint = new Color(0.16f, 0.28f, 0.40f, 0.9f) },
            new MapNode { Label = "MESS", WorldPos = new Vector2(-10.5f, -4.0f), RoomSize = new Vector2(28f, 18f), Tint = new Color(0.14f, 0.24f, 0.36f, 0.85f) },
            new MapNode { Label = "NODE B", WorldPos = new Vector2(0f, -6.5f), RoomSize = new Vector2(22f, 18f), Tint = new Color(0.18f, 0.30f, 0.42f, 0.9f) },
            new MapNode { Label = "VENT", WorldPos = new Vector2(10.0f, -4.0f), RoomSize = new Vector2(26f, 18f), Tint = new Color(0.14f, 0.24f, 0.36f, 0.85f) },
            new MapNode { Label = "CARGO", WorldPos = new Vector2(0f, -18.5f), RoomSize = new Vector2(34f, 20f), Tint = new Color(0.14f, 0.24f, 0.36f, 0.85f) },
            new MapNode { Label = "NODE C", WorldPos = new Vector2(0f, -34.5f), RoomSize = new Vector2(24f, 18f), Tint = new Color(0.16f, 0.34f, 0.44f, 0.9f) },
            new MapNode { Label = "LAB", WorldPos = new Vector2(-13.5f, -46.0f), RoomSize = new Vector2(36f, 24f), Tint = new Color(0.14f, 0.24f, 0.36f, 0.85f) },
            new MapNode { Label = "RELAY", WorldPos = new Vector2(13.0f, -48.5f), RoomSize = new Vector2(30f, 20f), Tint = new Color(0.14f, 0.24f, 0.36f, 0.85f) },
            new MapNode { Label = "LÒ P.Ứ", WorldPos = new Vector2(13.0f, -61.5f), RoomSize = new Vector2(32f, 20f), Tint = new Color(0.45f, 0.24f, 0.12f, 0.9f) }
        };

        private GameObject cardPanel;
        private RectTransform plotRect;
        private RectTransform playerBlip;
        private RectTransform objectiveBlip;
        private Image objectiveBlipImg;
        private RectTransform compassArrow;
        private TextMeshProUGUI compassDistanceText;

        private Transform reactorTarget;
        private Transform exitTarget;
        private Texture2D runtimeArrowTex;
        private Sprite runtimeArrowSprite;
        private bool userCollapsed = false;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureInScene()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;
            if (FindAnyObjectByType<TacticalMinimapHUD>(FindObjectsInactive.Include) != null) return;

            GameObject hudGo = GameObject.Find("HUD_Canvas");
            if (hudGo == null)
            {
                Canvas c = FindAnyObjectByType<Canvas>();
                if (c != null) hudGo = c.gameObject;
            }
            if (hudGo != null)
            {
                hudGo.AddComponent<TacticalMinimapHUD>();
            }
        }

        private void Awake()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                enabled = false;
                return;
            }
            BuildMinimapUi();
            if (cardPanel != null)
            {
                VietnameseUiFontUtility.EnsureValidFonts(cardPanel);
            }
        }

        private void OnDestroy()
        {
            if (runtimeArrowSprite != null) Destroy(runtimeArrowSprite);
            if (runtimeArrowTex != null) Destroy(runtimeArrowTex);
        }

        private void Update()
        {
            bool canInteractKey =
                !RoomLobbyUI.IsLobbyVisible &&
                !PauseMenuUI.IsPaused &&
                !SurvivorChatUI.IsTyping &&
                !DroneController.IsLocalOperatorFlying &&
                !HUDManager.IsAnyGameplayModalOpen &&
                !HUDManager.IsEndMatchVisible;

            if (canInteractKey && Keyboard.current != null && Keyboard.current.mKey.wasPressedThisFrame)
            {
                userCollapsed = !userCollapsed;
            }

            bool shouldShow =
                !userCollapsed &&
                !RoomLobbyUI.IsLobbyVisible &&
                !PauseMenuUI.IsPaused &&
                !DroneController.IsLocalOperatorFlying &&
                !HUDManager.IsAnyGameplayModalOpen &&
                !HUDManager.IsEndMatchVisible &&
                (PlayerController.Local == null || !PlayerController.Local.IsMonster) &&
                (GameManager.Instance == null || GameManager.Instance.IsPlaying);

            if (cardPanel != null && cardPanel.activeSelf != shouldShow)
            {
                cardPanel.SetActive(shouldShow);
            }

            if (!shouldShow) return;

            UpdateBlipsAndCompass();
        }

        private void UpdateBlipsAndCompass()
        {
            PlayerController local = PlayerController.Local;
            if (local == null || plotRect == null) return;

            Vector2 playerPos = local.transform.position;
            if (playerBlip != null)
            {
                playerBlip.anchoredPosition = WorldToPlotPos(playerPos);
            }

            bool evacuating = GameManager.Instance != null && GameManager.Instance.IsEvacuating;
            Vector2 targetPos = ResolveObjectiveWorldPos(evacuating);

            if (objectiveBlip != null)
            {
                objectiveBlip.anchoredPosition = WorldToPlotPos(targetPos);
                float pulse = 1.0f + 0.25f * Mathf.Sin(Time.unscaledTime * 5f);
                objectiveBlip.localScale = new Vector3(pulse, pulse, 1f);
                if (objectiveBlipImg != null)
                {
                    objectiveBlipImg.color = evacuating ? new Color(0.22f, 0.95f, 0.56f, 1f) : new Color(1.0f, 0.72f, 0.16f, 1f);
                }
            }

            Vector2 delta = targetPos - playerPos;
            float dist = delta.magnitude;
            if (compassArrow != null && dist > 0.1f)
            {
                // Arrow sprite points UP (+Y), so subtract 90 degrees from atan2
                float angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg - 90f;
                compassArrow.localRotation = Quaternion.Euler(0f, 0f, angle);
            }

            if (compassDistanceText != null)
            {
                string label = evacuating ? "LỐI RA" : "LÒ P.ỨNG";
                compassDistanceText.text = $"{label}: {Mathf.RoundToInt(dist)}m";
                compassDistanceText.color = evacuating ? new Color(0.32f, 0.96f, 0.65f, 1f) : new Color(1.0f, 0.80f, 0.30f, 1f);
            }
        }

        private Vector2 ResolveObjectiveWorldPos(bool evacuating)
        {
            if (evacuating)
            {
                if (exitTarget == null)
                {
                    ExitZone ez = FindAnyObjectByType<ExitZone>(FindObjectsInactive.Include);
                    if (ez != null) exitTarget = ez.transform;
                }
                return exitTarget != null ? (Vector2)exitTarget.position : new Vector2(-16.25f, 13f);
            }

            if (reactorTarget == null)
            {
                ReactorCoreInteractionProxy proxy = FindAnyObjectByType<ReactorCoreInteractionProxy>(FindObjectsInactive.Include);
                if (proxy != null)
                {
                    reactorTarget = proxy.transform;
                }
                else
                {
                    ReactorCoreConsole rx = FindAnyObjectByType<ReactorCoreConsole>(FindObjectsInactive.Include);
                    if (rx != null) reactorTarget = rx.transform;
                }
            }
            return reactorTarget != null ? (Vector2)reactorTarget.position : new Vector2(13f, -61.5f);
        }

        private Vector2 WorldToPlotPos(Vector2 worldPos)
        {
            if (plotRect == null) return Vector2.zero;
            float w = plotRect.rect.width > 10f ? plotRect.rect.width : 194f;
            float h = plotRect.rect.height > 10f ? plotRect.rect.height : 226f;

            float nx = Mathf.Clamp01((worldPos.x - WorldMinX) / (WorldMaxX - WorldMinX));
            float ny = Mathf.Clamp01((worldPos.y - WorldMinY) / (WorldMaxY - WorldMinY));
            return new Vector2((nx - 0.5f) * (w - 14f), (ny - 0.5f) * (h - 14f));
        }

        private void BuildMinimapUi()
        {
            if (cardPanel != null) return;
            TMP_FontAsset sharedFont = HUDManager.GetSharedVietnameseFont();

            cardPanel = new GameObject("TacticalMinimapCard", typeof(RectTransform), typeof(Image));
            cardPanel.transform.SetParent(transform, false);
            RectTransform cRt = cardPanel.GetComponent<RectTransform>();
            cRt.anchorMin = new Vector2(1f, 1f);
            cRt.anchorMax = new Vector2(1f, 1f);
            cRt.pivot = new Vector2(1f, 1f);
            cRt.anchoredPosition = new Vector2(-24f, -20f);
            cRt.sizeDelta = new Vector2(214f, 294f);
            cardPanel.GetComponent<Image>().color = new Color(0.045f, 0.075f, 0.125f, 0.88f);
            Outline outline = cardPanel.AddComponent<Outline>();
            outline.effectColor = new Color(0.22f, 0.74f, 0.97f, 0.50f);
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            // Header
            GameObject hdrGo = new GameObject("Header", typeof(RectTransform));
            hdrGo.transform.SetParent(cardPanel.transform, false);
            RectTransform hRt = hdrGo.GetComponent<RectTransform>();
            hRt.anchorMin = new Vector2(0f, 1f);
            hRt.anchorMax = new Vector2(1f, 1f);
            hRt.pivot = new Vector2(0.5f, 1f);
            hRt.anchoredPosition = new Vector2(0f, -6f);
            hRt.sizeDelta = new Vector2(-16f, 20f);
            TextMeshProUGUI hdrTxt = hdrGo.AddComponent<TextMeshProUGUI>();
            if (sharedFont != null) hdrTxt.font = sharedFont;
            hdrTxt.text = "SƠ ĐỒ TRẠM <color=#64748B>[M]</color>";
            hdrTxt.fontSize = 11.5f;
            hdrTxt.fontStyle = FontStyles.Bold;
            hdrTxt.color = new Color(0.22f, 0.74f, 0.97f, 1f);
            hdrTxt.alignment = TextAlignmentOptions.Center;

            // Schematic Plot Canvas
            GameObject plotGo = new GameObject("SchematicPlot", typeof(RectTransform), typeof(Image));
            plotGo.transform.SetParent(cardPanel.transform, false);
            plotRect = plotGo.GetComponent<RectTransform>();
            plotRect.anchorMin = new Vector2(0.5f, 0.5f);
            plotRect.anchorMax = new Vector2(0.5f, 0.5f);
            plotRect.pivot = new Vector2(0.5f, 0.5f);
            plotRect.anchoredPosition = new Vector2(0f, 2f);
            plotRect.sizeDelta = new Vector2(194f, 226f);
            plotGo.GetComponent<Image>().color = new Color(0.02f, 0.035f, 0.065f, 0.95f);

            // Corridor spines
            CreateCorridorBar(plotRect, new Vector2(0f, 39.5f), new Vector2(0f, -34.5f), 4f);
            CreateCorridorBar(plotRect, new Vector2(-16.25f, 13f), new Vector2(0f, 13f), 4f);
            CreateCorridorBar(plotRect, new Vector2(-14.5f, 28f), new Vector2(14.5f, 28f), 4f);
            CreateCorridorBar(plotRect, new Vector2(-10.5f, -4f), new Vector2(10f, -4f), 4f);
            CreateCorridorBar(plotRect, new Vector2(-13.5f, -47f), new Vector2(13f, -47f), 5f);
            CreateCorridorBar(plotRect, new Vector2(13f, -47f), new Vector2(13f, -61.5f), 5f);

            // Room nodes
            for (int i = 0; i < SchematicRooms.Length; i++)
            {
                MapNode node = SchematicRooms[i];
                GameObject roomGo = new GameObject($"Node_{node.Label}", typeof(RectTransform), typeof(Image));
                roomGo.transform.SetParent(plotRect, false);
                RectTransform rRt = roomGo.GetComponent<RectTransform>();
                rRt.anchoredPosition = WorldToPlotPos(node.WorldPos);
                rRt.sizeDelta = node.RoomSize;
                roomGo.GetComponent<Image>().color = node.Tint;

                GameObject lblGo = new GameObject("Lbl", typeof(RectTransform));
                lblGo.transform.SetParent(roomGo.transform, false);
                RectTransform lRt = lblGo.GetComponent<RectTransform>();
                lRt.anchorMin = Vector2.zero;
                lRt.anchorMax = Vector2.one;
                lRt.offsetMin = Vector2.zero;
                lRt.offsetMax = Vector2.zero;
                TextMeshProUGUI tmp = lblGo.AddComponent<TextMeshProUGUI>();
                if (sharedFont != null) tmp.font = sharedFont;
                tmp.text = node.Label;
                tmp.fontSize = 7.5f;
                tmp.fontStyle = FontStyles.Bold;
                tmp.color = new Color(0.88f, 0.94f, 1f, 0.85f);
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.raycastTarget = false;
            }

            // Objective Blip
            GameObject objGo = new GameObject("ObjectiveBlip", typeof(RectTransform), typeof(Image));
            objGo.transform.SetParent(plotRect, false);
            objectiveBlip = objGo.GetComponent<RectTransform>();
            objectiveBlip.sizeDelta = new Vector2(11f, 11f);
            objectiveBlipImg = objGo.GetComponent<Image>();
            objectiveBlipImg.color = new Color(1.0f, 0.72f, 0.16f, 1f);

            // Player Blip
            GameObject pGo = new GameObject("PlayerBlip", typeof(RectTransform), typeof(Image));
            pGo.transform.SetParent(plotRect, false);
            playerBlip = pGo.GetComponent<RectTransform>();
            playerBlip.sizeDelta = new Vector2(9f, 9f);
            pGo.GetComponent<Image>().color = new Color(0.15f, 0.95f, 1.0f, 1f);

            // Bottom Compass Row
            GameObject compRow = new GameObject("CompassRow", typeof(RectTransform));
            compRow.transform.SetParent(cardPanel.transform, false);
            RectTransform compRt = compRow.GetComponent<RectTransform>();
            compRt.anchorMin = new Vector2(0f, 0f);
            compRt.anchorMax = new Vector2(1f, 0f);
            compRt.pivot = new Vector2(0.5f, 0f);
            compRt.anchoredPosition = new Vector2(0f, 7f);
            compRt.sizeDelta = new Vector2(-18f, 24f);

            GameObject arrowGo = new GameObject("Arrow", typeof(RectTransform), typeof(Image));
            arrowGo.transform.SetParent(compRow.transform, false);
            compassArrow = arrowGo.GetComponent<RectTransform>();
            compassArrow.anchorMin = new Vector2(0f, 0.5f);
            compassArrow.anchorMax = new Vector2(0f, 0.5f);
            compassArrow.pivot = new Vector2(0.5f, 0.5f);
            compassArrow.anchoredPosition = new Vector2(14f, 0f);
            compassArrow.sizeDelta = new Vector2(16f, 16f);
            Image arrowImg = arrowGo.GetComponent<Image>();
            arrowImg.sprite = CreateArrowSprite();
            arrowImg.color = new Color(0.98f, 0.78f, 0.22f, 1f);

            GameObject distGo = new GameObject("DistanceText", typeof(RectTransform));
            distGo.transform.SetParent(compRow.transform, false);
            RectTransform distRt = distGo.GetComponent<RectTransform>();
            distRt.anchorMin = new Vector2(0f, 0f);
            distRt.anchorMax = new Vector2(1f, 1f);
            distRt.offsetMin = new Vector2(30f, 0f);
            distRt.offsetMax = Vector2.zero;
            compassDistanceText = distGo.AddComponent<TextMeshProUGUI>();
            if (sharedFont != null) compassDistanceText.font = sharedFont;
            compassDistanceText.text = "LÒ P.ỨNG: --m";
            compassDistanceText.fontSize = 12f;
            compassDistanceText.fontStyle = FontStyles.Bold;
            compassDistanceText.color = new Color(1.0f, 0.80f, 0.30f, 1f);
            compassDistanceText.alignment = TextAlignmentOptions.MidlineLeft;
            cardPanel.SetActive(false);
        }

        private void CreateCorridorBar(Transform parent, Vector2 fromWorld, Vector2 toWorld, float thickness)
        {
            Vector2 a = WorldToPlotPos(fromWorld);
            Vector2 b = WorldToPlotPos(toWorld);
            Vector2 mid = (a + b) * 0.5f;
            Vector2 diff = b - a;
            float len = diff.magnitude;

            GameObject go = new GameObject("Corridor", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = mid;
            rt.sizeDelta = new Vector2(len, thickness);
            rt.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(diff.y, diff.x) * Mathf.Rad2Deg);
            go.GetComponent<Image>().color = new Color(0.10f, 0.18f, 0.28f, 0.8f);
        }

        private Sprite CreateArrowSprite()
        {
            const int s = 24;
            runtimeArrowTex = new Texture2D(s, s, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
            for (int y = 0; y < s; y++)
            {
                float ny = (float)y / (s - 1);
                float halfWidth = (1f - ny) * 0.45f;
                for (int x = 0; x < s; x++)
                {
                    float nx = Mathf.Abs((float)x / (s - 1) - 0.5f);
                    bool inside = ny >= 0.12f && nx <= halfWidth;
                    runtimeArrowTex.SetPixel(x, y, inside ? Color.white : Color.clear);
                }
            }
            runtimeArrowTex.Apply();
            runtimeArrowSprite = Sprite.Create(runtimeArrowTex, new Rect(0f, 0f, s, s), new Vector2(0.5f, 0.5f));
            return runtimeArrowSprite;
        }
    }
}
