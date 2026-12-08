using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;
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
    /// Top-right Tactical Station Minimap baked from the scene's actual Tilemaps (1:1 aspect ratio)
    /// with real-time StationRepair markers, nearest-objective smart compass, and bilingual support.
    /// Toggleable with [M].
    /// </summary>
    public class TacticalMinimapHUD : MonoBehaviour
    {
        private struct MapLabelNode
        {
            public string ViLabel;
            public string EnLabel;
            public Vector2 WorldPos;
        }

        private struct StationBlipEntry
        {
            public StationRepair Station;
            public RectTransform Rect;
            public Image Image;
        }

        private struct ExitBlipEntry
        {
            public ExitZone Zone;
            public RectTransform Rect;
            public Image Image;
        }

        // Uniform 1:1 bounds covering Floor_Tilemap, Wall_Tilemap, and CrewQuarters (-27..25 = 52u wide, -71..49 = 120u tall)
        private const float DefaultMinX = -27f;
        private const float DefaultMaxX = 25f;
        private const float DefaultMinY = -71f;
        private const float DefaultMaxY = 49f;
        private const int PixelsPerUnit = 3;
        private const float PlotWidth = 164f;
        private const float PlotHeight = 378f;

        private static readonly MapLabelNode[] RoomLabels =
        {
            new MapLabelNode { ViLabel = "THỦY THỦ", EnLabel = "CREW", WorldPos = new Vector2(0f, 43.0f) },
            new MapLabelNode { ViLabel = "Y TẾ", EnLabel = "MEDBAY", WorldPos = new Vector2(-15.5f, 25.5f) },
            new MapLabelNode { ViLabel = "NODE A", EnLabel = "NODE A", WorldPos = new Vector2(-1.0f, 28.0f) },
            new MapLabelNode { ViLabel = "ALPHA", EnLabel = "ALPHA", WorldPos = new Vector2(16.0f, 28.0f) },
            new MapLabelNode { ViLabel = "LỐI RA", EnLabel = "EXIT", WorldPos = new Vector2(-17.0f, 13.0f) },
            new MapLabelNode { ViLabel = "KHÍ ÁP", EnLabel = "AIRLOCK", WorldPos = new Vector2(0.5f, 13.0f) },
            new MapLabelNode { ViLabel = "NHÀ ĂN", EnLabel = "MESS", WorldPos = new Vector2(-16.0f, -4.5f) },
            new MapLabelNode { ViLabel = "NODE B", EnLabel = "NODE B", WorldPos = new Vector2(0f, -2.5f) },
            new MapLabelNode { ViLabel = "ỐNG GIÓ", EnLabel = "VENT", WorldPos = new Vector2(15.5f, -4.5f) },
            new MapLabelNode { ViLabel = "KHO HÀNG", EnLabel = "CARGO", WorldPos = new Vector2(0f, -18.5f) },
            new MapLabelNode { ViLabel = "NODE C", EnLabel = "NODE C", WorldPos = new Vector2(0f, -34.5f) },
            new MapLabelNode { ViLabel = "KHO SÂU", EnLabel = "LAB", WorldPos = new Vector2(-14.0f, -46.5f) },
            new MapLabelNode { ViLabel = "TRẠM PHỤ", EnLabel = "RELAY", WorldPos = new Vector2(14.5f, -48.5f) },
            new MapLabelNode { ViLabel = "LÒ LÕI", EnLabel = "REACTOR", WorldPos = new Vector2(14.0f, -63.0f) }
        };

        private float worldMinX = DefaultMinX;
        private float worldMaxX = DefaultMaxX;
        private float worldMinY = DefaultMinY;
        private float worldMaxY = DefaultMaxY;

        private GameObject cardPanel;
        private RectTransform cardRect;
        private TextMeshProUGUI headerText;
        private RectTransform plotRect;
        private RawImage mapImage;
        private Texture2D bakedMapTex;
        private RectTransform playerBlip;
        private Image playerBlipImg;
        private RectTransform objectiveBlip;
        private Image objectiveBlipImg;
        private RectTransform compassArrow;
        private Image compassArrowImg;
        private TextMeshProUGUI compassDistanceText;

        private readonly List<(TextMeshProUGUI txt, MapLabelNode data)> roomLabelTexts = new List<(TextMeshProUGUI, MapLabelNode)>();
        private readonly List<StationBlipEntry> stationBlips = new List<StationBlipEntry>();
        private readonly List<ExitBlipEntry> exitBlips = new List<ExitBlipEntry>();

        private Transform reactorTarget;
        private float nextReactorLookupTime = 0f;
        private string cachedCompassText = null;
        private bool? cachedCompassMonsterMode = null;
        private Texture2D runtimeArrowTex;
        private Sprite runtimeArrowSprite;
        private bool userCollapsed = false;
        private bool lastIsMonster = false;
        private float markersRefreshCooldown = 0f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureInScene()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;
            if (FindAnyObjectByType<TacticalMinimapHUD>(FindObjectsInactive.Include) != null) return;

            GameObject hudGo = HUDManager.Instance != null ? HUDManager.Instance.gameObject : GameObject.Find("HUD_Canvas");
            if (hudGo == null)
            {
                Canvas[] canvases = FindObjectsByType<Canvas>(FindObjectsInactive.Include);
                for (int i = 0; i < canvases.Length; i++)
                {
                    if (canvases[i] != null && canvases[i].name != "LobbyCanvas")
                    {
                        hudGo = canvases[i].gameObject;
                        break;
                    }
                }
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

        private void OnEnable()
        {
            SceneManager.sceneLoaded += HandleSceneLoaded;
            GameLocalization.OnLanguageChanged += HandleLanguageChanged;
        }

        private void OnDisable()
        {
            SceneManager.sceneLoaded -= HandleSceneLoaded;
            GameLocalization.OnLanguageChanged -= HandleLanguageChanged;
        }

        private void OnDestroy()
        {
            if (bakedMapTex != null) Destroy(bakedMapTex);
            if (runtimeArrowSprite != null) Destroy(runtimeArrowSprite);
            if (runtimeArrowTex != null) Destroy(runtimeArrowTex);
        }

        private void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            reactorTarget = null;
            BakeMapTextureFromScene();
            RebuildDynamicMarkers();
        }

        private void HandleLanguageChanged(GameLanguage _)
        {
            RefreshLocalizedLabels();
            UpdateBlipsAndCompass();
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
                (GameManager.Instance == null || GameManager.Instance.IsPlaying);

            if (cardPanel != null && cardPanel.activeSelf != shouldShow)
            {
                cardPanel.SetActive(shouldShow);
                if (shouldShow)
                {
                    if (bakedMapTex == null) BakeMapTextureFromScene();
                    markersRefreshCooldown = 0f;
                    RebuildDynamicMarkers();
                    RefreshLocalizedLabels();
                }
            }

            if (!shouldShow) return;

            bool isMonster = PlayerController.Local != null && PlayerController.Local.IsMonster;
            if (isMonster != lastIsMonster)
            {
                lastIsMonster = isMonster;
                markersRefreshCooldown = 0f;
            }
            if (cardRect != null)
            {
                Vector2 targetAnchorPos = new Vector2(-20f, isMonster ? -68f : -18f);
                if (cardRect.anchoredPosition != targetAnchorPos)
                {
                    cardRect.anchoredPosition = targetAnchorPos;
                }
            }
            if (playerBlipImg != null)
            {
                playerBlipImg.color = isMonster
                    ? new Color(1.0f, 0.24f, 0.30f, 1f)
                    : new Color(0.15f, 0.95f, 1.0f, 1f);
            }

            markersRefreshCooldown -= Time.unscaledDeltaTime;
            if (markersRefreshCooldown <= 0f)
            {
                markersRefreshCooldown = 0.35f;
                UpdateStationAndExitBlips();
            }

            UpdateBlipsAndCompass();
        }

        private void UpdateStationAndExitBlips()
        {
            if (stationBlips.Count == 0 && exitBlips.Count == 0)
            {
                RebuildDynamicMarkers();
            }

            bool isMonster = PlayerController.Local != null && PlayerController.Local.IsMonster;

            for (int i = 0; i < stationBlips.Count; i++)
            {
                StationBlipEntry entry = stationBlips[i];
                if (entry.Station == null || entry.Rect == null) continue;

                // Hide repair task station markers for Shade
                bool show = !isMonster && entry.Station.IsActiveForMatch;
                if (entry.Rect.gameObject.activeSelf != show)
                {
                    entry.Rect.gameObject.SetActive(show);
                }

                if (show && entry.Image != null)
                {
                    entry.Image.color = entry.Station.IsCompleted
                        ? new Color(0.20f, 0.85f, 0.50f, 0.72f)
                        : new Color(0.98f, 0.76f, 0.18f, 0.95f);
                    float size = entry.Station.IsCompleted ? 5f : 6.5f;
                    entry.Rect.sizeDelta = new Vector2(size, size);
                }
            }

            bool evacuating = GameManager.Instance != null && GameManager.Instance.IsEvacuating;
            for (int i = 0; i < exitBlips.Count; i++)
            {
                ExitBlipEntry entry = exitBlips[i];
                if (entry.Rect == null || entry.Image == null) continue;

                entry.Image.color = evacuating
                    ? new Color(0.22f, 0.96f, 0.58f, 0.95f)
                    : new Color(0.20f, 0.65f, 0.45f, 0.45f);
                float size = evacuating ? 8f : 6f;
                entry.Rect.sizeDelta = new Vector2(size, size);
            }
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

            bool isMonster = local.IsMonster;
            bool evacuating = GameManager.Instance != null && GameManager.Instance.IsEvacuating;

            if (isMonster)
            {
                if (objectiveBlip != null && objectiveBlip.gameObject.activeSelf)
                {
                    objectiveBlip.gameObject.SetActive(false);
                }
                if (compassArrow != null && compassArrow.gameObject.activeSelf)
                {
                    compassArrow.gameObject.SetActive(false);
                }
                if (compassDistanceText != null)
                {
                    if (cachedCompassMonsterMode != true)
                    {
                        cachedCompassMonsterMode = true;
                        compassDistanceText.rectTransform.offsetMin = new Vector2(0f, 0f);
                        compassDistanceText.alignment = TextAlignmentOptions.Center;
                    }
                    string nextText = evacuating
                        ? (GameLocalization.IsEnglish ? "EXIT UNLOCKED" : "CỬA THOÁT ĐÃ MỞ")
                        : (GameLocalization.IsEnglish ? "HUNTING" : "ĐANG SĂN MỒI");
                    if (!string.Equals(cachedCompassText, nextText, System.StringComparison.Ordinal))
                    {
                        cachedCompassText = nextText;
                        compassDistanceText.text = nextText;
                    }
                    compassDistanceText.color = evacuating
                        ? new Color(0.32f, 0.96f, 0.65f, 1f)
                        : new Color(0.95f, 0.35f, 0.40f, 1f);
                }
                return;
            }

            if (objectiveBlip != null && !objectiveBlip.gameObject.activeSelf)
            {
                objectiveBlip.gameObject.SetActive(true);
            }
            if (compassArrow != null && !compassArrow.gameObject.activeSelf)
            {
                compassArrow.gameObject.SetActive(true);
            }
            if (compassDistanceText != null && cachedCompassMonsterMode != false)
            {
                cachedCompassMonsterMode = false;
                compassDistanceText.rectTransform.offsetMin = new Vector2(26f, 0f);
                compassDistanceText.alignment = TextAlignmentOptions.MidlineLeft;
            }

            Vector2 targetPos = ResolveObjectiveWorldPos(playerPos, evacuating, out string targetKind);

            if (objectiveBlip != null)
            {
                objectiveBlip.anchoredPosition = WorldToPlotPos(targetPos);
                float pulse = 1.0f + 0.25f * Mathf.Sin(Time.unscaledTime * 5f);
                objectiveBlip.localScale = new Vector3(pulse, pulse, 1f);
                if (objectiveBlipImg != null)
                {
                    objectiveBlipImg.color = targetKind switch
                    {
                        "EXIT" => new Color(0.22f, 0.96f, 0.58f, 1f),
                        "REPAIR" => new Color(0.98f, 0.76f, 0.18f, 1f),
                        _ => new Color(1.0f, 0.45f, 0.16f, 1f)
                    };
                }
            }

            Vector2 delta = targetPos - playerPos;
            float dist = delta.magnitude;
            if (compassArrow != null && dist > 0.1f)
            {
                float angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg - 90f;
                compassArrow.localRotation = Quaternion.Euler(0f, 0f, angle);
            }

            Color statusColor = targetKind switch
            {
                "EXIT" => new Color(0.32f, 0.96f, 0.65f, 1f),
                "REPAIR" => new Color(0.98f, 0.80f, 0.28f, 1f),
                _ => new Color(1.0f, 0.56f, 0.24f, 1f)
            };

            if (compassArrowImg != null) compassArrowImg.color = statusColor;

            if (compassDistanceText != null)
            {
                string label = targetKind switch
                {
                    "EXIT" => GameLocalization.IsEnglish ? "EXIT" : "LỐI THOÁT",
                    "REPAIR" => GameLocalization.IsEnglish ? "REPAIR" : "TRẠM SỬA",
                    _ => GameLocalization.IsEnglish ? "REACTOR" : "LÒ PHẢN ỨNG"
                };
                string nextCompass = $"{label}: {Mathf.RoundToInt(dist)}m";
                if (!string.Equals(cachedCompassText, nextCompass, System.StringComparison.Ordinal))
                {
                    cachedCompassText = nextCompass;
                    compassDistanceText.text = nextCompass;
                }
                compassDistanceText.color = statusColor;
            }
        }

        private Vector2 ResolveObjectiveWorldPos(Vector2 playerPos, bool evacuating, out string targetKind)
        {
            if (evacuating)
            {
                targetKind = "EXIT";
                Vector2 bestPos = new Vector2(-16.25f, 13f);
                float bestDistSqr = float.MaxValue;
                for (int i = 0; i < exitBlips.Count; i++)
                {
                    ExitZone ez = exitBlips[i].Zone;
                    if (ez == null || !ez.gameObject.activeInHierarchy) continue;
                    Vector2 p = ez.transform.position;
                    float d = (p - playerPos).sqrMagnitude;
                    if (d < bestDistSqr)
                    {
                        bestDistSqr = d;
                        bestPos = p;
                    }
                }
                return bestPos;
            }

            // Stage 1a: if repairs still remain, point to nearest incomplete active repair station
            bool repairsPending = GameManager.Instance != null &&
                                  GameManager.Instance.RepairedMachinesCount < GameManager.Instance.RequiredRepairs;
            if (repairsPending)
            {
                Vector2 nearestStationPos = Vector2.zero;
                float bestStationSqr = float.MaxValue;
                bool foundStation = false;

                for (int i = 0; i < stationBlips.Count; i++)
                {
                    StationRepair st = stationBlips[i].Station;
                    if (st == null || !st.IsActiveForMatch || st.IsCompleted) continue;
                    Vector2 p = st.transform.position;
                    float d = (p - playerPos).sqrMagnitude;
                    if (d < bestStationSqr)
                    {
                        bestStationSqr = d;
                        nearestStationPos = p;
                        foundStation = true;
                    }
                }

                if (foundStation)
                {
                    targetKind = "REPAIR";
                    return nearestStationPos;
                }
            }

            // Stage 1b: repairs done -> head to Reactor Core
            targetKind = "REACTOR";
            if (reactorTarget == null && Time.unscaledTime >= nextReactorLookupTime)
            {
                nextReactorLookupTime = Time.unscaledTime + 1.0f;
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
            return reactorTarget != null ? (Vector2)reactorTarget.position : new Vector2(13f, -64f);
        }

        private Vector2 WorldToPlotPos(Vector2 worldPos)
        {
            if (plotRect == null) return Vector2.zero;
            float w = plotRect.rect.width > 10f ? plotRect.rect.width : PlotWidth;
            float h = plotRect.rect.height > 10f ? plotRect.rect.height : PlotHeight;

            float nx = Mathf.Clamp01((worldPos.x - worldMinX) / Mathf.Max(1f, worldMaxX - worldMinX));
            float ny = Mathf.Clamp01((worldPos.y - worldMinY) / Mathf.Max(1f, worldMaxY - worldMinY));
            return new Vector2((nx - 0.5f) * w, (ny - 0.5f) * h);
        }

        private void BuildMinimapUi()
        {
            if (cardPanel != null) return;
            TMP_FontAsset sharedFont = HUDManager.GetSharedVietnameseFont();
            TMP_FontAsset monoFont = VietnameseUiFontUtility.GetMonoFont();

            cardPanel = new GameObject("TacticalMinimapCard", typeof(RectTransform), typeof(Canvas), typeof(Image));
            cardPanel.transform.SetParent(transform, false);
            Canvas cardCanvas = cardPanel.GetComponent<Canvas>();
            cardCanvas.overrideSorting = false;
            cardRect = cardPanel.GetComponent<RectTransform>();
            RectTransform cRt = cardRect;
            cRt.anchorMin = new Vector2(1f, 1f);
            cRt.anchorMax = new Vector2(1f, 1f);
            cRt.pivot = new Vector2(1f, 1f);
            cRt.anchoredPosition = new Vector2(-24f, -18f);
            cRt.sizeDelta = new Vector2(PlotWidth + 20f, PlotHeight + 62f);
            SciFiUiTheme.ApplyChamferedCard(cardPanel, SciFiUiTheme.HudCardBg, SciFiUiTheme.BorderCyan, 2f, SciFiUiTheme.AccentCyan);

            // Header
            GameObject hdrGo = new GameObject("Header", typeof(RectTransform));
            hdrGo.transform.SetParent(cardPanel.transform, false);
            RectTransform hRt = hdrGo.GetComponent<RectTransform>();
            hRt.anchorMin = new Vector2(0f, 1f);
            hRt.anchorMax = new Vector2(1f, 1f);
            hRt.pivot = new Vector2(0.5f, 1f);
            hRt.anchoredPosition = new Vector2(0f, -7f);
            hRt.sizeDelta = new Vector2(-14f, 20f);
            headerText = hdrGo.AddComponent<TextMeshProUGUI>();
            if (monoFont != null) headerText.font = monoFont;
            else if (sharedFont != null) headerText.font = sharedFont;
            headerText.fontSize = 13f;
            headerText.fontStyle = FontStyles.Bold;
            headerText.color = SciFiUiTheme.AccentCyan;
            headerText.alignment = TextAlignmentOptions.Center;

            // Baked 1:1 Tilemap Plot
            GameObject plotGo = new GameObject("SchematicPlot", typeof(RectTransform), typeof(RawImage));
            plotGo.transform.SetParent(cardPanel.transform, false);
            plotRect = plotGo.GetComponent<RectTransform>();
            plotRect.anchorMin = new Vector2(0.5f, 0.5f);
            plotRect.anchorMax = new Vector2(0.5f, 0.5f);
            plotRect.pivot = new Vector2(0.5f, 0.5f);
            plotRect.anchoredPosition = new Vector2(0f, 2f);
            plotRect.sizeDelta = new Vector2(PlotWidth, PlotHeight);
            mapImage = plotGo.GetComponent<RawImage>();
            mapImage.color = Color.white;

            BakeMapTextureFromScene();

            // Compact Room Labels at actual room coordinates
            roomLabelTexts.Clear();
            for (int i = 0; i < RoomLabels.Length; i++)
            {
                MapLabelNode node = RoomLabels[i];
                GameObject lblGo = new GameObject($"Lbl_{node.EnLabel}", typeof(RectTransform));
                lblGo.transform.SetParent(plotRect, false);
                RectTransform lRt = lblGo.GetComponent<RectTransform>();
                lRt.anchoredPosition = WorldToPlotPos(node.WorldPos);
                lRt.sizeDelta = new Vector2(68f, 14f);

                TextMeshProUGUI tmp = lblGo.AddComponent<TextMeshProUGUI>();
                if (monoFont != null) tmp.font = monoFont;
                else if (sharedFont != null) tmp.font = sharedFont;
                tmp.fontSize = 8.6f;
                tmp.fontStyle = FontStyles.Bold;
                tmp.color = new Color(0.86f, 0.94f, 1.0f, 0.86f);
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.raycastTarget = false;
                roomLabelTexts.Add((tmp, node));
            }

            // Objective Blip
            GameObject objGo = new GameObject("ObjectiveBlip", typeof(RectTransform), typeof(Image));
            objGo.transform.SetParent(plotRect, false);
            objectiveBlip = objGo.GetComponent<RectTransform>();
            objectiveBlip.sizeDelta = new Vector2(10f, 10f);
            objectiveBlipImg = objGo.GetComponent<Image>();
            objectiveBlipImg.color = new Color(0.98f, 0.76f, 0.18f, 1f);
            objectiveBlipImg.raycastTarget = false;

            // Player Blip (always rendered on top)
            GameObject pGo = new GameObject("PlayerBlip", typeof(RectTransform), typeof(Image), typeof(Outline));
            pGo.transform.SetParent(plotRect, false);
            playerBlip = pGo.GetComponent<RectTransform>();
            playerBlip.sizeDelta = new Vector2(8f, 8f);
            playerBlipImg = pGo.GetComponent<Image>();
            playerBlipImg.color = new Color(0.15f, 0.95f, 1.0f, 1f);
            playerBlipImg.raycastTarget = false;
            Outline pOut = pGo.GetComponent<Outline>();
            pOut.effectColor = Color.white;
            pOut.effectDistance = new Vector2(1f, -1f);

            // Bottom Compass Row
            GameObject compRow = new GameObject("CompassRow", typeof(RectTransform));
            compRow.transform.SetParent(cardPanel.transform, false);
            RectTransform compRt = compRow.GetComponent<RectTransform>();
            compRt.anchorMin = new Vector2(0f, 0f);
            compRt.anchorMax = new Vector2(1f, 0f);
            compRt.pivot = new Vector2(0.5f, 0f);
            compRt.anchoredPosition = new Vector2(0f, 7f);
            compRt.sizeDelta = new Vector2(-16f, 24f);

            GameObject arrowGo = new GameObject("Arrow", typeof(RectTransform), typeof(Image));
            arrowGo.transform.SetParent(compRow.transform, false);
            compassArrow = arrowGo.GetComponent<RectTransform>();
            compassArrow.anchorMin = new Vector2(0f, 0.5f);
            compassArrow.anchorMax = new Vector2(0f, 0.5f);
            compassArrow.pivot = new Vector2(0.5f, 0.5f);
            compassArrow.anchoredPosition = new Vector2(12f, 0f);
            compassArrow.sizeDelta = new Vector2(15f, 15f);
            compassArrowImg = arrowGo.GetComponent<Image>();
            compassArrowImg.sprite = CreateArrowSprite();
            compassArrowImg.color = new Color(0.98f, 0.78f, 0.22f, 1f);

            GameObject distGo = new GameObject("DistanceText", typeof(RectTransform));
            distGo.transform.SetParent(compRow.transform, false);
            RectTransform distRt = distGo.GetComponent<RectTransform>();
            distRt.anchorMin = new Vector2(0f, 0f);
            distRt.anchorMax = new Vector2(1f, 1f);
            distRt.offsetMin = new Vector2(26f, 0f);
            distRt.offsetMax = Vector2.zero;
            compassDistanceText = distGo.AddComponent<TextMeshProUGUI>();
            if (sharedFont != null) compassDistanceText.font = sharedFont;
            compassDistanceText.fontSize = 12.5f;
            compassDistanceText.fontStyle = FontStyles.Bold;
            compassDistanceText.color = new Color(1.0f, 0.80f, 0.30f, 1f);
            compassDistanceText.alignment = TextAlignmentOptions.MidlineLeft;

            RebuildDynamicMarkers();
            RefreshLocalizedLabels();
            cardPanel.SetActive(false);
        }

        private void RefreshLocalizedLabels()
        {
            if (headerText != null)
            {
                headerText.text = GameLocalization.Text("SƠ ĐỒ TRẠM <color=#64748B>[M]</color>", "STATION MAP <color=#64748B>[M]</color>");
            }

            for (int i = 0; i < roomLabelTexts.Count; i++)
            {
                var (tmp, node) = roomLabelTexts[i];
                if (tmp != null)
                {
                    tmp.text = GameLocalization.Text(node.ViLabel, node.EnLabel);
                }
            }
        }

        private void RebuildDynamicMarkers()
        {
            if (plotRect == null) return;

            for (int i = 0; i < stationBlips.Count; i++)
            {
                if (stationBlips[i].Rect != null) Destroy(stationBlips[i].Rect.gameObject);
            }
            stationBlips.Clear();

            for (int i = 0; i < exitBlips.Count; i++)
            {
                if (exitBlips[i].Rect != null) Destroy(exitBlips[i].Rect.gameObject);
            }
            exitBlips.Clear();

            StationRepair[] stations = FindObjectsByType<StationRepair>(FindObjectsInactive.Include);
            for (int i = 0; i < stations.Length; i++)
            {
                StationRepair st = stations[i];
                if (st == null) continue;

                GameObject go = new GameObject($"Blip_Station_{st.name}", typeof(RectTransform), typeof(Image));
                go.transform.SetParent(plotRect, false);
                RectTransform rt = go.GetComponent<RectTransform>();
                rt.anchoredPosition = WorldToPlotPos(st.transform.position);
                rt.sizeDelta = new Vector2(6f, 6f);

                Image img = go.GetComponent<Image>();
                img.color = new Color(0.98f, 0.76f, 0.18f, 0.95f);
                img.raycastTarget = false;
                bool isMonster = PlayerController.Local != null && PlayerController.Local.IsMonster;
                go.SetActive(!isMonster && st.IsActiveForMatch);

                stationBlips.Add(new StationBlipEntry { Station = st, Rect = rt, Image = img });
            }

            ExitZone[] exits = FindObjectsByType<ExitZone>(FindObjectsInactive.Include);
            for (int i = 0; i < exits.Length; i++)
            {
                ExitZone ez = exits[i];
                if (ez == null) continue;

                GameObject go = new GameObject($"Blip_Exit_{ez.name}", typeof(RectTransform), typeof(Image));
                go.transform.SetParent(plotRect, false);
                RectTransform rt = go.GetComponent<RectTransform>();
                rt.anchoredPosition = WorldToPlotPos(ez.transform.position);
                rt.sizeDelta = new Vector2(6f, 6f);

                Image img = go.GetComponent<Image>();
                img.color = new Color(0.20f, 0.65f, 0.45f, 0.45f);
                img.raycastTarget = false;

                exitBlips.Add(new ExitBlipEntry { Zone = ez, Rect = rt, Image = img });
            }

            if (objectiveBlip != null) objectiveBlip.SetAsLastSibling();
            if (playerBlip != null) playerBlip.SetAsLastSibling();
        }

        private void BakeMapTextureFromScene()
        {
            if (bakedMapTex != null)
            {
                Destroy(bakedMapTex);
                bakedMapTex = null;
            }

            worldMinX = DefaultMinX;
            worldMaxX = DefaultMaxX;
            worldMinY = DefaultMinY;
            worldMaxY = DefaultMaxY;

            int gridW = Mathf.RoundToInt(worldMaxX - worldMinX);
            int gridH = Mathf.RoundToInt(worldMaxY - worldMinY);
            int texW = gridW * PixelsPerUnit;
            int texH = gridH * PixelsPerUnit;

            bakedMapTex = new Texture2D(texW, texH, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };

            Color32 bgCol = new Color32(7, 13, 24, 245);
            Color32 floorCol = new Color32(24, 46, 74, 245);
            Color32 wallCol = new Color32(78, 128, 168, 255);

            Color32[] pixels = new Color32[texW * texH];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = bgCol;

            Tilemap[] tilemaps = FindObjectsByType<Tilemap>(FindObjectsInactive.Exclude);
            // Pass 1: paint floors
            for (int t = 0; t < tilemaps.Length; t++)
            {
                Tilemap tm = tilemaps[t];
                if (tm == null || !tm.gameObject.activeInHierarchy) continue;
                if (!tm.name.ToLowerInvariant().Contains("floor")) continue;
                PaintTilemapCells(tm, pixels, texW, texH, floorCol);
            }

            // Pass 2: paint walls on top so corridors and doorways read sharply
            for (int t = 0; t < tilemaps.Length; t++)
            {
                Tilemap tm = tilemaps[t];
                if (tm == null || !tm.gameObject.activeInHierarchy) continue;
                if (!tm.name.ToLowerInvariant().Contains("wall")) continue;
                PaintTilemapCells(tm, pixels, texW, texH, wallCol);
            }

            bakedMapTex.SetPixels32(pixels);
            bakedMapTex.Apply();

            if (mapImage != null)
            {
                mapImage.texture = bakedMapTex;
            }
        }

        private void PaintTilemapCells(Tilemap tm, Color32[] pixels, int texW, int texH, Color32 color)
        {
            tm.CompressBounds();
            BoundsInt bounds = tm.cellBounds;
            Vector3 halfCell = tm.layoutGrid != null ? tm.layoutGrid.cellSize * 0.5f : new Vector3(0.5f, 0.5f, 0f);

            for (int y = bounds.yMin; y < bounds.yMax; y++)
            {
                for (int x = bounds.xMin; x < bounds.xMax; x++)
                {
                    Vector3Int cell = new Vector3Int(x, y, 0);
                    if (!tm.HasTile(cell)) continue;

                    Vector3 worldCenter = tm.CellToWorld(cell) + halfCell;
                    int gx = Mathf.FloorToInt(worldCenter.x - worldMinX);
                    int gy = Mathf.FloorToInt(worldCenter.y - worldMinY);
                    if (gx < 0 || gy < 0) continue;

                    int px0 = gx * PixelsPerUnit;
                    int py0 = gy * PixelsPerUnit;
                    for (int dy = 0; dy < PixelsPerUnit; dy++)
                    {
                        int py = py0 + dy;
                        if (py < 0 || py >= texH) continue;
                        int rowOffset = py * texW;
                        for (int dx = 0; dx < PixelsPerUnit; dx++)
                        {
                            int px = px0 + dx;
                            if (px < 0 || px >= texW) continue;
                            pixels[rowOffset + px] = color;
                        }
                    }
                }
            }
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
