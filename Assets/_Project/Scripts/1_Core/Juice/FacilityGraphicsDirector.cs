using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Juice
{
    /// <summary>
    /// Full-map client/host atmospheric & material polish director (strictly View layer).
    /// Zero execution on DedicatedServer / GraphicsDeviceType.Null.
    /// Applies:
    /// 1. Smooth pixel-normal material upgrade for Floor/Wall tilemaps.
    /// 2. Selective HDR Emissive pass for screens, terminals, pods, beacons & cryo tanks.
    /// 3. Single-mesh batched Wall-Floor Contact AO across the station.
    /// 4. Single-mesh batched Soft Prop Contact Shadows + floor wear decals.
    /// 5. Dynamic CharacterContactShadow synced to stealth/visibility alpha.
    /// 6. Ambient camera dust + sector-specific atmospheric particles across all rooms.
    /// </summary>
    public sealed class FacilityGraphicsDirector : MonoBehaviour
    {
        public static FacilityGraphicsDirector Instance { get; private set; }

        private const string SceneRootName = "FacilityGraphicsDirector_SceneRoot";

        private static readonly string[] EmissiveIncludeTokens =
        {
            "Terminal", "Console", "Monitor", "Screen", "Pod", "Specimen", "Xeno", "Cryo", "Bio",
            "EKG", "Beacon", "Lamp", "Fluorescent", "Neon", "Indicator", "Reactor",
            "Dynamo", "Substation", "Junction", "Radar", "Switchboard", "Capacitor", "Battery",
            "Alarm", "Glassboard", "Dispenser", "Keypad", "Panel", "XRay", "CRT", "LED", "Laser", "Scanner"
        };

        private static readonly string[] EmissiveExcludeTokens =
        {
            "Shadow", "Decal", "Blood", "Grime", "AO", "Baseboard", "Frame", "Doorway", "Door", "Sign", "Crate",
            "Table", "Chair", "Sofa", "Stool", "Cabinet", "Locker", "Wall", "Floor", "Cart", "Box"
        };

        private static readonly string[] PropShadowExcludeTokens =
        {
            "Shadow", "Decal", "Light", "Lamp", "Indicator", "Wall", "AO", "Baseboard", "Grime",
            "Blood", "Paper", "Clutter", "Smear", "Mat", "Hatch", "Beam", "Mask", "Sign", "Stencil",
            "Pipe", "Conduit", "Vent", "Cable", "Fan", "Blade", "Spark", "Mist", "Vapor", "Steam",
            "Wire", "Overlay", "Glow", "Track", "Hazard", "Line", "Strip", "Floor", "Barricade",
            "Glass", "Screen", "Door"
        };

        private static bool hooksRegistered;
        private static Texture2D sharedSoftRadialTex;
        private static Texture2D sharedSoftOvalTex;
        private static Texture2D sharedScuffTex;
        private static Texture2D sharedHorrorDecalAtlas;
        private static Sprite sharedOvalSprite;

        private Transform cameraDustTransform;
        private float nextCharacterScanTime;

        private static bool IsDedicatedHeadless =>
            GameBootstrap.CurrentMode == LaunchMode.DedicatedServer ||
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            hooksRegistered = false;
            Instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrap()
        {
            if (IsDedicatedHeadless) return;

            if (!hooksRegistered)
            {
                hooksRegistered = true;
                SceneManager.sceneLoaded += HandleSceneLoaded;
            }

            GetOrCreate()?.ApplyToCurrentScene();
        }

        private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (IsDedicatedHeadless) return;
            GetOrCreate()?.ApplyToCurrentScene();
        }

        public static FacilityGraphicsDirector GetOrCreate()
        {
            if (IsDedicatedHeadless) return null;
            if (Instance != null) return Instance;

            FacilityGraphicsDirector existing = FindAnyObjectByType<FacilityGraphicsDirector>(FindObjectsInactive.Include);
            if (existing != null)
            {
                Instance = existing;
                return existing;
            }

            GameObject go = new GameObject("FacilityGraphicsDirector");
            if (Application.isPlaying)
            {
                DontDestroyOnLoad(go);
            }
            Instance = go.AddComponent<FacilityGraphicsDirector>();
            return Instance;
        }

        /// <summary>
        /// Safe entry point for Editor preview/screenshot scripts as well as runtime bootstrap.
        /// </summary>
        public void ApplyToCurrentScene()
        {
            if (IsDedicatedHeadless) return;

            GameObject existingRoot = GameObject.Find(SceneRootName);
            if (existingRoot != null)
            {
                if (Application.isPlaying)
                {
                    SyncCharacterShadows();
                    return;
                }
                DestroyImmediate(existingRoot);
            }

            GameObject sceneRoot = new GameObject(SceneRootName);
            Transform root = sceneRoot.transform;

            Material pixelSmoothMat = Resources.Load<Material>("Materials/M_Sprite_Lit_PixelSmooth_Runtime");
            Material emissiveMat = Resources.Load<Material>("Materials/M_Sprite_Lit_Emissive");
            Material unlitBaseMat = LoadUnlitBaseMaterial();

            UpgradeTilemapMaterials(pixelSmoothMat);
            ApplySelectiveEmissivePass(emissiveMat);
            StandardizeStandingPropSorting();

            CollectExistingShadowPositions(out List<Vector2> existingWallShadows, out List<Vector2> existingPropShadows);

            BuildWallFloorAoMesh(root, unlitBaseMat, existingWallShadows);
            BuildPropContactShadowsMesh(root, unlitBaseMat, existingPropShadows);
            BuildFloorWearDecalsMesh(root, unlitBaseMat);
            BuildHorrorStorytellingDecalsMesh(root, unlitBaseMat);
            SpawnHorrorGroundFog(root);
            SpawnPropBounceLights(root);
            SpawnAllSectorAmbientParticles(root, unlitBaseMat);
            FacilityPropAnimator.AttachToRoot(sceneRoot, unlitBaseMat);
            if (sceneRoot.GetComponent<ShadeProximityLightDisruptor>() == null)
            {
                sceneRoot.AddComponent<ShadeProximityLightDisruptor>();
            }
            SyncCharacterShadows();

            SceneLight2DCuller.RefreshIfActive();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private void LateUpdate()
        {
            if (IsDedicatedHeadless || !Application.isPlaying) return;

            if (cameraDustTransform != null)
            {
                UnityEngine.Camera cam = SceneLight2DCuller.GetMainCameraCached();
                if (cam != null)
                {
                    Vector3 p = cam.transform.position;
                    cameraDustTransform.position = new Vector3(p.x, p.y, 0f);
                }
            }

            if (Time.unscaledTime >= nextCharacterScanTime)
            {
                nextCharacterScanTime = Time.unscaledTime + 0.45f;
                SyncCharacterShadows();
            }
        }

        private static Material LoadUnlitBaseMaterial()
        {
            Material mat = Resources.Load<Material>("Materials/M_Sprite_Unlit_Runtime");
            if (mat != null) return mat;
            Shader fallback = Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default") ?? Shader.Find("Sprites/Default");
            return new Material(fallback) { hideFlags = HideFlags.HideAndDontSave };
        }

        private static void UpgradeTilemapMaterials(Material pixelSmoothMat)
        {
            if (pixelSmoothMat == null) return;

            TilemapRenderer[] renderers = FindObjectsByType<TilemapRenderer>(FindObjectsInactive.Include);
            for (int i = 0; i < renderers.Length; i++)
            {
                TilemapRenderer tr = renderers[i];
                if (tr == null) continue;

                string n = tr.gameObject.name;
                if (!n.Contains("Floor", StringComparison.OrdinalIgnoreCase) &&
                    !n.Contains("Wall", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Material current = tr.sharedMaterial;
                if (current == null ||
                    current.name.StartsWith("Sprite-Lit-Default", StringComparison.OrdinalIgnoreCase) ||
                    current.name.StartsWith("M_Sprite_Lit_PixelSmooth", StringComparison.OrdinalIgnoreCase))
                {
                    tr.sharedMaterial = pixelSmoothMat;
                }
            }
        }

        private static void ApplySelectiveEmissivePass(Material emissiveMat)
        {
            if (emissiveMat == null) return;

            SpriteRenderer[] sprites = FindObjectsByType<SpriteRenderer>(FindObjectsInactive.Exclude);
            for (int i = 0; i < sprites.Length; i++)
            {
                SpriteRenderer sr = sprites[i];
                if (sr == null || !sr.enabled || sr.sprite == null) continue;
                if (sr.GetComponentInParent<PlayerController>(true) != null) continue;
                if (sr.GetComponentInParent<ShadeVisualView>(true) != null) continue;
                if (sr.GetComponentInParent<DroneController>(true) != null) continue;

                string layer = sr.sortingLayerName;
                if (layer == "Floor" || layer == "Characters" || layer == "OverheadUI") continue;

                string goName = sr.gameObject.name;
                if (ContainsAny(goName, EmissiveExcludeTokens)) continue;
                if (!ContainsAny(goName, EmissiveIncludeTokens)) continue;

                Material cur = sr.sharedMaterial;
                if (cur == null ||
                    cur.name.StartsWith("Sprite-Lit", StringComparison.OrdinalIgnoreCase) ||
                    cur.name.StartsWith("M_Sprite_Lit_PixelSmooth", StringComparison.OrdinalIgnoreCase))
                {
                    sr.sharedMaterial = emissiveMat;
                }
            }
        }

        private static void CollectExistingShadowPositions(out List<Vector2> wallShadows, out List<Vector2> propShadows)
        {
            wallShadows = new List<Vector2>(128);
            propShadows = new List<Vector2>(128);

            SpriteRenderer[] sprites = FindObjectsByType<SpriteRenderer>(FindObjectsInactive.Exclude);
            for (int i = 0; i < sprites.Length; i++)
            {
                SpriteRenderer sr = sprites[i];
                if (sr == null) continue;
                string n = sr.gameObject.name;
                Vector2 pos = sr.transform.position;

                if (n.Contains("Shadow_Wall", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("VP3_AO_", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("Baseboard", StringComparison.OrdinalIgnoreCase))
                {
                    wallShadows.Add(pos);
                }
                else if (n.Contains("Shadow", StringComparison.OrdinalIgnoreCase))
                {
                    propShadows.Add(pos);
                }
            }
        }

        private static void BuildWallFloorAoMesh(Transform root, Material unlitBaseMat, List<Vector2> existingWallShadows)
        {
            Tilemap[] tilemaps = FindObjectsByType<Tilemap>(FindObjectsInactive.Exclude);
            var pairs = new List<(Tilemap floor, Tilemap wall)>(4);

            for (int i = 0; i < tilemaps.Length; i++)
            {
                Tilemap tm = tilemaps[i];
                if (tm == null) continue;
                string n = tm.gameObject.name;
                if (!n.Contains("Floor", StringComparison.OrdinalIgnoreCase)) continue;

                Transform parent = tm.transform.parent;
                if (parent == null) continue;

                Tilemap pairedWall = null;
                for (int j = 0; j < tilemaps.Length; j++)
                {
                    Tilemap cand = tilemaps[j];
                    if (cand != null && cand != tm && cand.transform.parent == parent &&
                        cand.gameObject.name.Contains("Wall", StringComparison.OrdinalIgnoreCase))
                    {
                        pairedWall = cand;
                        break;
                    }
                }

                if (pairedWall != null)
                {
                    pairs.Add((tm, pairedWall));
                }
            }

            if (pairs.Count == 0) return;

            var verts = new List<Vector3>(2048);
            var uvs = new List<Vector2>(2048);
            var colors = new List<Color>(2048);
            var tris = new List<int>(3072);

            Color innerCol = new Color(0f, 0f, 0f, 0.44f);
            Color outerCol = new Color(0f, 0f, 0f, 0.0f);
            const float aoDepth = 0.34f;

            for (int p = 0; p < pairs.Count; p++)
            {
                Tilemap floorTm = pairs[p].floor;
                Tilemap wallTm = pairs[p].wall;
                BoundsInt bounds = floorTm.cellBounds;
                Vector3 cellSize = floorTm.cellSize;
                float halfW = cellSize.x * 0.5f;
                float halfH = cellSize.y * 0.5f;

                for (int x = bounds.xMin; x < bounds.xMax; x++)
                {
                    for (int y = bounds.yMin; y < bounds.yMax; y++)
                    {
                        Vector3Int cell = new Vector3Int(x, y, 0);
                        if (!floorTm.HasTile(cell) || wallTm.HasTile(cell)) continue;

                        Vector3 ctr = floorTm.GetCellCenterWorld(cell);

                        // North wall -> gradient fading south
                        if (wallTm.HasTile(new Vector3Int(x, y + 1, 0)))
                        {
                            Vector2 edgeCtr = new Vector2(ctr.x, ctr.y + halfH - aoDepth * 0.5f);
                            if (!IsNearAny(edgeCtr, existingWallShadows, 0.85f))
                            {
                                AddAoQuad(verts, uvs, colors, tris,
                                    new Vector2(ctr.x - halfW, ctr.y + halfH),
                                    new Vector2(ctr.x + halfW, ctr.y + halfH),
                                    new Vector2(ctr.x + halfW, ctr.y + halfH - aoDepth),
                                    new Vector2(ctr.x - halfW, ctr.y + halfH - aoDepth),
                                    innerCol, innerCol, outerCol, outerCol);
                            }
                        }

                        // South wall -> gradient fading north
                        if (wallTm.HasTile(new Vector3Int(x, y - 1, 0)))
                        {
                            Vector2 edgeCtr = new Vector2(ctr.x, ctr.y - halfH + aoDepth * 0.5f);
                            if (!IsNearAny(edgeCtr, existingWallShadows, 0.85f))
                            {
                                AddAoQuad(verts, uvs, colors, tris,
                                    new Vector2(ctr.x - halfW, ctr.y - halfH + aoDepth),
                                    new Vector2(ctr.x + halfW, ctr.y - halfH + aoDepth),
                                    new Vector2(ctr.x + halfW, ctr.y - halfH),
                                    new Vector2(ctr.x - halfW, ctr.y - halfH),
                                    outerCol, outerCol, innerCol, innerCol);
                            }
                        }

                        // West wall -> gradient fading east
                        if (wallTm.HasTile(new Vector3Int(x - 1, y, 0)))
                        {
                            Vector2 edgeCtr = new Vector2(ctr.x - halfW + aoDepth * 0.5f, ctr.y);
                            if (!IsNearAny(edgeCtr, existingWallShadows, 0.85f))
                            {
                                AddAoQuad(verts, uvs, colors, tris,
                                    new Vector2(ctr.x - halfW, ctr.y + halfH),
                                    new Vector2(ctr.x - halfW + aoDepth, ctr.y + halfH),
                                    new Vector2(ctr.x - halfW + aoDepth, ctr.y - halfH),
                                    new Vector2(ctr.x - halfW, ctr.y - halfH),
                                    innerCol, outerCol, outerCol, innerCol);
                            }
                        }

                        // East wall -> gradient fading west
                        if (wallTm.HasTile(new Vector3Int(x + 1, y, 0)))
                        {
                            Vector2 edgeCtr = new Vector2(ctr.x + halfW - aoDepth * 0.5f, ctr.y);
                            if (!IsNearAny(edgeCtr, existingWallShadows, 0.85f))
                            {
                                AddAoQuad(verts, uvs, colors, tris,
                                    new Vector2(ctr.x + halfW - aoDepth, ctr.y + halfH),
                                    new Vector2(ctr.x + halfW, ctr.y + halfH),
                                    new Vector2(ctr.x + halfW, ctr.y - halfH),
                                    new Vector2(ctr.x + halfW - aoDepth, ctr.y - halfH),
                                    outerCol, innerCol, innerCol, outerCol);
                            }
                        }
                    }
                }
            }

            if (verts.Count == 0) return;

            Material mat = new Material(unlitBaseMat)
            {
                mainTexture = Texture2D.whiteTexture,
                hideFlags = HideFlags.HideAndDontSave
            };
            CreateMeshRendererObject("Facility_WallFloorAO", root, verts, uvs, colors, tris, mat, "Floor", 1);
        }

        private static void BuildPropContactShadowsMesh(Transform root, Material unlitBaseMat, List<Vector2> existingPropShadows)
        {
            SpriteRenderer[] sprites = FindObjectsByType<SpriteRenderer>(FindObjectsInactive.Exclude);
            var verts = new List<Vector3>(512);
            var uvs = new List<Vector2>(512);
            var colors = new List<Color>(512);
            var tris = new List<int>(768);

            Color shadowTint = new Color(0f, 0f, 0f, 0.46f);

            for (int i = 0; i < sprites.Length; i++)
            {
                SpriteRenderer sr = sprites[i];
                if (sr == null || !sr.enabled || sr.sprite == null) continue;

                string layer = sr.sortingLayerName;
                if (layer == "Floor" || layer == "Characters" || layer == "OverheadUI") continue;

                if (sr.GetComponentInParent<PlayerController>(true) != null) continue;
                if (sr.GetComponentInParent<ShadeVisualView>(true) != null) continue;
                if (sr.GetComponentInParent<DroneController>(true) != null) continue;
                if (sr.GetComponentInParent<TheLastSignal.Entities.Environment.DoorController>(true) != null) continue;
                if (sr.GetComponentInParent<Tilemap>(true) != null) continue;

                string goName = sr.gameObject.name;
                if (ContainsAny(goName, PropShadowExcludeTokens)) continue;

                Bounds b = sr.bounds;
                float w = b.size.x;
                float h = b.size.y;
                if (w < 0.48f || w > 5.5f || h < 0.40f || h > 5.5f) continue;

                Vector2 shadowPos = new Vector2(b.center.x, b.min.y + Mathf.Min(0.14f, h * 0.12f));
                if (IsNearAny(shadowPos, existingPropShadows, 0.72f)) continue;

                float sw = Mathf.Clamp(w * 0.92f, 0.55f, 3.8f);
                float sh = Mathf.Clamp(h * 0.28f, 0.24f, 0.85f);
                float hw = sw * 0.5f;
                float hh = sh * 0.5f;

                AddAoQuad(verts, uvs, colors, tris,
                    new Vector2(shadowPos.x - hw, shadowPos.y + hh),
                    new Vector2(shadowPos.x + hw, shadowPos.y + hh),
                    new Vector2(shadowPos.x + hw, shadowPos.y - hh),
                    new Vector2(shadowPos.x - hw, shadowPos.y - hh),
                    shadowTint, shadowTint, shadowTint, shadowTint);
            }

            if (verts.Count == 0) return;

            Material shadowMat = new Material(unlitBaseMat)
            {
                mainTexture = GetSoftOvalTexture(),
                hideFlags = HideFlags.HideAndDontSave
            };
            CreateMeshRendererObject("Facility_PropContactShadows", root, verts, uvs, colors, tris, shadowMat, "Floor", 3);
        }

        private static void BuildFloorWearDecalsMesh(Transform root, Material unlitBaseMat)
        {
            Tilemap floorTm = null;
            Tilemap wallTm = null;
            Tilemap[] tilemaps = FindObjectsByType<Tilemap>(FindObjectsInactive.Exclude);
            for (int i = 0; i < tilemaps.Length; i++)
            {
                if (tilemaps[i] == null) continue;
                if (tilemaps[i].gameObject.name == "Floor_Tilemap") floorTm = tilemaps[i];
                else if (tilemaps[i].gameObject.name == "Wall_Tilemap") wallTm = tilemaps[i];
            }

            if (floorTm == null) return;

            Vector2[] anchors =
            {
                new Vector2(-17.8f, 29.2f), new Vector2(-13.2f, 26.2f), // MedBay corners
                new Vector2(-14.8f, -2.5f), new Vector2(-9.2f, -6.2f),  // Mess Hall open floor
                new Vector2(-2.2f, -1.5f), new Vector2(2.4f, -4.8f), new Vector2(0.8f, -1.2f), // NodeB Hub
                new Vector2(-2.2f, 11.4f), new Vector2(1.8f, 14.8f),    // Airlock perimeter
                new Vector2(-11.4f, -14.2f), new Vector2(-3.2f, -16.8f), new Vector2(2.2f, -11.4f), // Cargo Hold
                new Vector2(14.8f, 26.4f), new Vector2(17.6f, 29.5f),   // Console Alpha
                new Vector2(-15.6f, -45.2f), new Vector2(-10.4f, -48.6f), // Xeno-Bio Lab
                new Vector2(13.2f, -12.6f), new Vector2(16.4f, -7.2f),  // VentShaft
                new Vector2(-2.4f, 41.2f), new Vector2(2.2f, 44.5f),    // Crew Quarters
                new Vector2(-23.2f, 18.0f), new Vector2(-23.2f, 6.0f)   // West Spine corridor
            };

            var verts = new List<Vector3>(128);
            var uvs = new List<Vector2>(128);
            var colors = new List<Color>(128);
            var tris = new List<int>(192);

            System.Random rng = new System.Random(1337);
            for (int i = 0; i < anchors.Length; i++)
            {
                Vector3Int cell = floorTm.WorldToCell(anchors[i]);
                if (!floorTm.HasTile(cell)) continue;
                if (wallTm != null && wallTm.HasTile(cell)) continue;

                float size = 1.15f + (float)rng.NextDouble() * 0.85f;
                float half = size * 0.5f;
                float alpha = 0.085f + (float)rng.NextDouble() * 0.045f;
                bool warmRust = (i % 3) == 1;
                Color tint = warmRust
                    ? new Color(0.14f, 0.09f, 0.06f, alpha)
                    : new Color(0.03f, 0.05f, 0.07f, alpha);

                Vector2 pos = anchors[i];
                AddAoQuad(verts, uvs, colors, tris,
                    new Vector2(pos.x - half, pos.y + half),
                    new Vector2(pos.x + half, pos.y + half),
                    new Vector2(pos.x + half, pos.y - half),
                    new Vector2(pos.x - half, pos.y - half),
                    tint, tint, tint, tint);
            }

            if (verts.Count == 0) return;

            Material wearMat = new Material(unlitBaseMat)
            {
                mainTexture = GetSoftScuffTexture(),
                hideFlags = HideFlags.HideAndDontSave
            };
            CreateMeshRendererObject("Facility_FloorWearDecals", root, verts, uvs, colors, tris, wearMat, "Floor", 1);
        }

        private static void BuildHorrorStorytellingDecalsMesh(Transform root, Material unlitBaseMat)
        {
            Tilemap floorTm = null;
            Tilemap wallTm = null;
            Tilemap[] tilemaps = FindObjectsByType<Tilemap>(FindObjectsInactive.Exclude);
            for (int i = 0; i < tilemaps.Length; i++)
            {
                if (tilemaps[i] == null) continue;
                if (tilemaps[i].gameObject.name == "Floor_Tilemap") floorTm = tilemaps[i];
                else if (tilemaps[i].gameObject.name == "Wall_Tilemap") wallTm = tilemaps[i];
            }
            if (floorTm == null) return;

            // (pos, quadrant 0=blood splatter, 1=drag smear, 2=3-claw gouge, 3=bio-ichor, size, rotDeg)
            var placements = new (Vector2 pos, int quad, float size, float rotDeg)[]
            {
                // MedBay autopsy & corridor doorway
                (new Vector2(-14.3f, 27.6f), 0, 1.15f, 18f),
                (new Vector2(-13.8f, 26.8f), 1, 1.45f, -32f),
                (new Vector2(-12.2f, 27.9f), 2, 0.92f, 82f),
                // VentShaft entry (ambush claw marks & blood smear)
                (new Vector2(13.8f, -10.8f), 2, 1.05f, 14f),
                (new Vector2(15.2f, -6.4f), 0, 1.00f, 140f),
                (new Vector2(15.8f, -4.6f), 1, 1.35f, 75f),
                // Xeno-Bio Archive pods & containment breach
                (new Vector2(-14.9f, -47.2f), 3, 1.35f, 24f),
                (new Vector2(-10.8f, -47.4f), 3, 1.25f, -55f),
                (new Vector2(-12.8f, -45.6f), 2, 0.95f, 110f),
                // Cargo Hold crates & loading rail
                (new Vector2(-5.2f, -17.6f), 1, 1.55f, 12f),
                (new Vector2(-1.4f, -15.4f), 0, 1.10f, 65f),
                (new Vector2(1.8f, -18.2f), 2, 0.95f, -18f),
                // West & East spines (ominous trail signs)
                (new Vector2(-23.2f, 15.2f), 1, 1.40f, 88f),
                (new Vector2(-23.2f, 9.4f), 2, 0.88f, 4f),
                (new Vector2(15.4f, 12.6f), 0, 0.98f, -40f),
                (new Vector2(15.4f, 9.2f), 2, 0.90f, 165f),
                // Airlock decon & South spine threshold
                (new Vector2(-0.8f, 11.8f), 1, 1.30f, 35f),
                (new Vector2(0.0f, -29.8f), 3, 1.15f, -10f)
            };

            var verts = new List<Vector3>(placements.Length * 4);
            var uvs = new List<Vector2>(placements.Length * 4);
            var colors = new List<Color>(placements.Length * 4);
            var tris = new List<int>(placements.Length * 6);

            for (int i = 0; i < placements.Length; i++)
            {
                var p = placements[i];
                Vector3Int cell = floorTm.WorldToCell(p.pos);
                if (!floorTm.HasTile(cell)) continue;
                if (wallTm != null && wallTm.HasTile(cell)) continue;

                float rad = p.rotDeg * Mathf.Deg2Rad;
                float c = Mathf.Cos(rad);
                float s = Mathf.Sin(rad);
                float h = p.size * 0.5f;

                Vector2 tl = p.pos + new Vector2(-h * c - h * s, -h * s + h * c);
                Vector2 tr = p.pos + new Vector2(h * c - h * s, h * s + h * c);
                Vector2 br = p.pos + new Vector2(h * c + h * s, h * s - h * c);
                Vector2 bl = p.pos + new Vector2(-h * c + h * s, -h * s - h * c);

                float uMin = (p.quad % 2) * 0.5f;
                float vMin = (p.quad / 2) * 0.5f;
                float uMax = uMin + 0.5f;
                float vMax = vMin + 0.5f;

                Color tint = p.quad == 3
                    ? new Color(0.18f, 0.52f, 0.34f, 0.42f)
                    : (p.quad == 2 ? new Color(0.45f, 0.48f, 0.52f, 0.46f) : new Color(0.32f, 0.03f, 0.04f, 0.50f));

                int idx = verts.Count;
                verts.Add(new Vector3(tl.x, tl.y, 0f));
                verts.Add(new Vector3(tr.x, tr.y, 0f));
                verts.Add(new Vector3(br.x, br.y, 0f));
                verts.Add(new Vector3(bl.x, bl.y, 0f));

                uvs.Add(new Vector2(uMin, vMax));
                uvs.Add(new Vector2(uMax, vMax));
                uvs.Add(new Vector2(uMax, vMin));
                uvs.Add(new Vector2(uMin, vMin));

                colors.Add(tint);
                colors.Add(tint);
                colors.Add(tint);
                colors.Add(tint);

                tris.Add(idx);
                tris.Add(idx + 1);
                tris.Add(idx + 2);
                tris.Add(idx);
                tris.Add(idx + 2);
                tris.Add(idx + 3);
            }

            if (verts.Count == 0) return;

            Material decalMat = new Material(unlitBaseMat)
            {
                mainTexture = GetHorrorDecalAtlas(),
                hideFlags = HideFlags.HideAndDontSave
            };
            CreateMeshRendererObject("Facility_HorrorStoryDecals", root, verts, uvs, colors, tris, decalMat, "Floor", 2);
        }

        private static float SmoothStep01(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        private static Texture2D GetHorrorDecalAtlas()
        {
            if (sharedHorrorDecalAtlas != null) return sharedHorrorDecalAtlas;

            const int size = 128;
            const int half = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                int qy = y / half;
                float ly = ((y % half) + 0.5f) / half * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    int qx = x / half;
                    float lx = ((x % half) + 0.5f) / half * 2f - 1f;
                    int quad = qy * 2 + qx;
                    float a = 0f;

                    if (quad == 0)
                    {
                        // Dried arterial splatter
                        float d = Mathf.Sqrt(lx * lx + ly * ly);
                        float n = Mathf.PerlinNoise(lx * 3.8f + 4.1f, ly * 3.8f + 2.7f);
                        float pool = SmoothStep01(0.75f, 0.25f, d + (n - 0.5f) * 0.45f);
                        float drop1 = SmoothStep01(0.18f, 0.05f, Vector2.Distance(new Vector2(lx, ly), new Vector2(0.55f, 0.42f)));
                        float drop2 = SmoothStep01(0.15f, 0.04f, Vector2.Distance(new Vector2(lx, ly), new Vector2(-0.52f, -0.38f)));
                        a = Mathf.Clamp01(Mathf.Max(pool, Mathf.Max(drop1, drop2)));
                    }
                    else if (quad == 1)
                    {
                        // Drag smear streaks
                        float env = SmoothStep01(0.95f, 0.15f, Mathf.Abs(lx)) * SmoothStep01(0.70f, 0.08f, Mathf.Abs(ly));
                        float streak = Mathf.Abs(Mathf.Sin(ly * 14f + Mathf.PerlinNoise(lx * 3f + 9f, ly * 2f) * 2.2f));
                        float n = Mathf.PerlinNoise(lx * 2.8f + 1.1f, ly * 5.2f + 6.4f);
                        a = Mathf.Clamp01(env * (0.35f + 0.65f * streak) * n * 1.45f);
                    }
                    else if (quad == 2)
                    {
                        // 3-claw metallic gouge marks
                        float lenFade = SmoothStep01(0.90f, 0.35f, Mathf.Abs(ly));
                        float warp = (Mathf.PerlinNoise(ly * 5f + 2f, lx * 2f) - 0.5f) * 0.08f;
                        float g1 = SmoothStep01(0.065f, 0.015f, Mathf.Abs(lx + 0.28f + warp));
                        float g2 = SmoothStep01(0.070f, 0.016f, Mathf.Abs(lx + warp * 0.6f));
                        float g3 = SmoothStep01(0.065f, 0.015f, Mathf.Abs(lx - 0.28f + warp));
                        a = Mathf.Clamp01(Mathf.Max(g1, Mathf.Max(g2, g3)) * lenFade);
                    }
                    else
                    {
                        // Bio-ichor stain
                        float d = Mathf.Sqrt(lx * lx * 0.9f + ly * ly * 1.15f);
                        float n1 = Mathf.PerlinNoise(lx * 3.1f + 11.2f, ly * 3.1f + 5.8f);
                        float n2 = Mathf.PerlinNoise(lx * 7.5f + 3.4f, ly * 7.5f + 8.1f);
                        a = SmoothStep01(0.82f, 0.20f, d + (n1 - 0.5f) * 0.55f) * (0.55f + 0.45f * n2);
                    }

                    // Guarantee zero alpha at quadrant borders to eliminate hard square edges
                    a *= SmoothStep01(0.98f, 0.72f, Mathf.Max(Mathf.Abs(lx), Mathf.Abs(ly)));
                    px[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }

            tex.SetPixels(px);
            tex.Apply(false, true);
            sharedHorrorDecalAtlas = tex;
            return tex;
        }

        private static void SpawnHorrorGroundFog(Transform root)
        {
            Material fogMat = Resources.Load<Material>("Materials/M_Horror_GroundFog");
            if (fogMat == null || fogMat.shader == null || fogMat.shader.name == "Hidden/InternalErrorShader")
            {
                return;
            }

            GameObject fogRoot = new GameObject("Facility_HorrorGroundFog");
            fogRoot.transform.SetParent(root, false);

            var zones = new (string name, Vector2 pos, Vector2 size, Color color)[]
            {
                ("GroundFog_XenoLab", new Vector2(-13.0f, -46.5f), new Vector2(12.0f, 9.0f), new Color(0.22f, 0.86f, 0.68f, 0.16f)),
                ("GroundFog_MedBay", new Vector2(-15.5f, 27.8f), new Vector2(11.0f, 8.0f), new Color(0.46f, 0.78f, 0.88f, 0.12f)),
                ("GroundFog_Airlock", new Vector2(-0.5f, 13.0f), new Vector2(9.0f, 7.0f), new Color(0.54f, 0.78f, 0.96f, 0.14f)),
                ("GroundFog_CargoHold", new Vector2(-2.5f, -15.5f), new Vector2(13.0f, 9.0f), new Color(0.48f, 0.56f, 0.66f, 0.11f)),
                ("GroundFog_NodeBSouth", new Vector2(-0.2f, -3.5f), new Vector2(10.0f, 8.0f), new Color(0.36f, 0.48f, 0.62f, 0.10f))
            };

            for (int i = 0; i < zones.Length; i++)
            {
                var z = zones[i];
                var verts = new List<Vector3>(4);
                var uvs = new List<Vector2>(4);
                var colors = new List<Color>(4);
                var tris = new List<int>(6);
                float hw = z.size.x * 0.5f;
                float hh = z.size.y * 0.5f;
                AddAoQuad(verts, uvs, colors, tris,
                    new Vector2(z.pos.x - hw, z.pos.y + hh),
                    new Vector2(z.pos.x + hw, z.pos.y + hh),
                    new Vector2(z.pos.x + hw, z.pos.y - hh),
                    new Vector2(z.pos.x - hw, z.pos.y - hh),
                    z.color, z.color, z.color, z.color);
                CreateMeshRendererObject(z.name, fogRoot.transform, verts, uvs, colors, tris, fogMat, "Floor", 13);
            }
        }

        private static void EnsureNodeBHubGuideLight(Transform root)
        {
            if (GameObject.Find("Facility_NodeB_HubGuideLight") != null) return;

            GameObject go = new GameObject("Facility_NodeB_HubGuideLight");
            go.transform.SetParent(root, false);
            go.transform.position = new Vector3(-0.2f, -3.3f, 0f);

            Light2D light = go.AddComponent<Light2D>();
            light.lightType = Light2D.LightType.Point;
            light.color = new Color(0.55f, 0.78f, 1.0f, 1f);
            light.intensity = 0.52f;
            light.pointLightInnerRadius = 1.0f;
            light.pointLightOuterRadius = 7.2f;
            light.falloffIntensity = 0.60f;
            light.volumetricEnabled = true;
            light.volumeIntensity = 0.045f;
        }

        private static void StandardizeStandingPropSorting()
        {
            var tallStandingProps = new HashSet<string>(StringComparer.Ordinal)
            {
                "Prop_Bedroom_Pod_02_Ready",
                "Prop_Bedroom_Pod_03_Occupied",
                "Prop_Bedroom_Pod_04_Standby",
                "Prop_MedBay_Surgical_Cart",
                "Prop_Suit_Lockers",
                "Prop_Airlock_Equipment_Locker",
                "Prop_NodeB_Center_Pedestal",
                "Decor_Left_Storage_Rack",
                "Prop_Lab_Concept_Central_Workbench",
                "Prop_Lab_Concept_Mega_Containment_Chamber",
                "Prop_Lab_Xeno_Pod_Intact",
                "Prop_Lab_Xeno_Pod_Dissolved"
            };

            SpriteRenderer[] sprites = FindObjectsByType<SpriteRenderer>(FindObjectsInactive.Exclude);
            for (int i = 0; i < sprites.Length; i++)
            {
                SpriteRenderer sr = sprites[i];
                if (sr == null || sr.sprite == null) continue;

                string n = sr.gameObject.name;
                if (n == "ContactShadow" && sr.transform.parent != null &&
                    sr.transform.parent.name.StartsWith("Prop_Bedroom_Pod_", StringComparison.Ordinal))
                {
                    sr.sortingLayerName = "Floor";
                    sr.sortingOrder = 3;
                    continue;
                }

                if (tallStandingProps.Contains(n) && sr.sortingLayerName != "Characters")
                {
                    sr.sortingLayerName = "Characters";
                    sr.sortingOrder = Mathf.RoundToInt(-(sr.bounds.min.y + 0.12f) * 100f);
                }
            }
        }

        private static void SpawnPropBounceLights(Transform root)
        {
            GameObject bounceRoot = new GameObject("Facility_PropBounceLights");
            bounceRoot.transform.SetParent(root, false);
            Transform parent = bounceRoot.transform;

            // 1. Junction / Node A + 4 sector doorway guides
            AddBounceLight(parent, "Bounce_NodeA_SubstationGlow", new Vector3(0.00f, 28.00f, 0f),
                new Color(1.00f, 0.56f, 0.22f, 1f), intensity: 0.58f, innerR: 0.6f, outerR: 5.8f, volIntensity: 0.04f);
            AddBounceLight(parent, "Bounce_NodeA_CrossFill", new Vector3(0.00f, 28.10f, 0f),
                new Color(0.48f, 0.72f, 1.00f, 1f), intensity: 0.36f, innerR: 1.2f, outerR: 8.4f, volIntensity: 0.025f);
            AddBounceLight(parent, "Bounce_NodeA_ExitNorth", new Vector3(0.00f, 31.60f, 0f),
                new Color(0.50f, 0.76f, 1.00f, 1f), intensity: 0.28f, innerR: 0.4f, outerR: 3.2f, volIntensity: 0f);
            AddBounceLight(parent, "Bounce_NodeA_ExitSouth", new Vector3(0.00f, 24.40f, 0f),
                new Color(0.50f, 0.76f, 1.00f, 1f), intensity: 0.28f, innerR: 0.4f, outerR: 3.2f, volIntensity: 0f);
            AddBounceLight(parent, "Bounce_NodeA_ExitWest", new Vector3(-3.60f, 28.00f, 0f),
                new Color(0.50f, 0.76f, 1.00f, 1f), intensity: 0.28f, innerR: 0.4f, outerR: 3.2f, volIntensity: 0f);
            AddBounceLight(parent, "Bounce_NodeA_ExitEast", new Vector3(3.60f, 28.00f, 0f),
                new Color(0.50f, 0.76f, 1.00f, 1f), intensity: 0.28f, innerR: 0.4f, outerR: 3.2f, volIntensity: 0f);

            // 2. Crew Quarters (Vending fridge, Workstation, Sofa & Crate corner)
            AddBounceLight(parent, "Bounce_Crew_VendingCool", new Vector3(-2.60f, 47.05f, 0f),
                new Color(0.36f, 0.86f, 1.00f, 1f), intensity: 0.64f, innerR: 0.35f, outerR: 3.4f, volIntensity: 0.035f);
            AddBounceLight(parent, "Bounce_Crew_WorkstationGlow", new Vector3(-4.10f, 47.05f, 0f),
                new Color(0.36f, 0.94f, 0.68f, 1f), intensity: 0.48f, innerR: 0.30f, outerR: 2.8f, volIntensity: 0.02f);
            AddBounceLight(parent, "Bounce_Crew_SofaWarm", new Vector3(4.10f, 41.65f, 0f),
                new Color(1.00f, 0.80f, 0.54f, 1f), intensity: 0.50f, innerR: 0.40f, outerR: 4.0f, volIntensity: 0f);
            AddBounceLight(parent, "Bounce_Crew_CrateCornerWarm", new Vector3(-4.20f, 41.00f, 0f),
                new Color(1.00f, 0.76f, 0.48f, 1f), intensity: 0.46f, innerR: 0.35f, outerR: 3.6f, volIntensity: 0f);

            // 3. VentShaft ceiling fan rim (no volumetric blob) + task console amber focal
            AddBounceLight(parent, "Bounce_VentShaft_FanHub", new Vector3(16.50f, -0.80f, 0f),
                new Color(0.62f, 0.86f, 1.00f, 1f), intensity: 0.56f, innerR: 0.35f, outerR: 3.0f, volIntensity: 0f);
            AddBounceLight(parent, "Bounce_VentShaft_TaskFocal", new Vector3(16.50f, -4.50f, 0f),
                new Color(1.00f, 0.72f, 0.34f, 1f), intensity: 0.50f, innerR: 0.40f, outerR: 3.6f, volIntensity: 0f);
            AddBounceLight(parent, "Bounce_VentShaft_SouthPassage", new Vector3(15.20f, -9.20f, 0f),
                new Color(0.42f, 0.64f, 0.85f, 1f), intensity: 0.34f, innerR: 0.50f, outerR: 5.5f, volIntensity: 0f);

            // 4. Xeno-Bio Archive Workbench & Cryo Vault
            AddBounceLight(parent, "Bounce_XenoLab_WorkbenchLamp", new Vector3(-13.50f, -44.50f, 0f),
                new Color(0.64f, 0.92f, 1.00f, 1f), intensity: 0.62f, innerR: 0.50f, outerR: 5.0f, volIntensity: 0.03f);
            AddBounceLight(parent, "Bounce_XenoLab_CryoVault", new Vector3(-16.50f, -42.95f, 0f),
                new Color(0.28f, 0.80f, 1.00f, 1f), intensity: 0.48f, innerR: 0.35f, outerR: 3.2f, volIntensity: 0.02f);

            // 5. Console Alpha server rack aisles (subtle so 6-screen Mainframe remains focal)
            AddBounceLight(parent, "Bounce_ConsoleAlpha_NorthAisle", new Vector3(15.50f, 31.40f, 0f),
                new Color(0.22f, 0.88f, 0.68f, 1f), intensity: 0.28f, innerR: 0.45f, outerR: 3.8f, volIntensity: 0f);
            AddBounceLight(parent, "Bounce_ConsoleAlpha_SouthAisle", new Vector3(14.50f, 25.40f, 0f),
                new Color(0.22f, 0.82f, 0.76f, 1f), intensity: 0.24f, innerR: 0.45f, outerR: 3.5f, volIntensity: 0f);

            // 6. Mess Hall warm serving counter focal & dining table pools
            AddBounceLight(parent, "Bounce_MessHall_CounterFocal", new Vector3(-13.80f, -0.80f, 0f),
                new Color(1.00f, 0.76f, 0.40f, 1f), intensity: 0.58f, innerR: 0.50f, outerR: 4.6f, volIntensity: 0.03f);
            AddBounceLight(parent, "Bounce_MessHall_TableNE", new Vector3(-10.80f, -2.50f, 0f),
                new Color(1.00f, 0.74f, 0.40f, 1f), intensity: 0.46f, innerR: 0.40f, outerR: 3.8f, volIntensity: 0f);
            AddBounceLight(parent, "Bounce_MessHall_TableSW", new Vector3(-14.60f, -5.80f, 0f),
                new Color(1.00f, 0.72f, 0.38f, 1f), intensity: 0.44f, innerR: 0.40f, outerR: 3.8f, volIntensity: 0f);

            // 7. Cargo Hold rail & terminal focal highlights
            AddBounceLight(parent, "Bounce_CargoHold_RailAccent", new Vector3(-0.50f, -18.50f, 0f),
                new Color(1.00f, 0.74f, 0.38f, 1f), intensity: 0.46f, innerR: 0.70f, outerR: 5.4f, volIntensity: 0.03f);
            AddBounceLight(parent, "Bounce_CargoHold_TaskTerminal", new Vector3(-2.75f, -19.57f, 0f),
                new Color(0.32f, 0.88f, 0.65f, 1f), intensity: 0.40f, innerR: 0.35f, outerR: 3.0f, volIntensity: 0f);

            // 8. Power Relay industrial hub floor wash
            AddBounceLight(parent, "Bounce_PowerRelay_HubWash", new Vector3(12.50f, -46.50f, 0f),
                new Color(0.40f, 0.78f, 1.00f, 1f), intensity: 0.46f, innerR: 0.80f, outerR: 6.4f, volIntensity: 0.04f);
        }

        private static void AddBounceLight(
            Transform parent,
            string name,
            Vector3 position,
            Color color,
            float intensity,
            float innerR,
            float outerR,
            float volIntensity)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = position;

            Light2D light = go.AddComponent<Light2D>();
            light.lightType = Light2D.LightType.Point;
            light.color = color;
            light.intensity = intensity;
            light.pointLightInnerRadius = innerR;
            light.pointLightOuterRadius = outerR;
            light.falloffIntensity = 0.58f;
            TheLastSignal.Systems.Lighting.RuntimeLight2DUtility.ConfigureGameplaySortingLayers(light);
            if (volIntensity > 0.001f)
            {
                light.volumetricEnabled = true;
                light.volumeIntensity = volIntensity;
            }
        }

        private void SpawnAllSectorAmbientParticles(Transform root, Material unlitBaseMat)
        {
            Material particleMat = new Material(unlitBaseMat)
            {
                mainTexture = GetSoftRadialTexture(),
                hideFlags = HideFlags.HideAndDontSave
            };

            Material mistMat = new Material(unlitBaseMat)
            {
                mainTexture = GetSoftScuffTexture(),
                hideFlags = HideFlags.HideAndDontSave
            };

            GameObject vfxRoot = new GameObject("FacilityGraphicsDirector_VFX");
            vfxRoot.transform.SetParent(root, false);
            Transform parent = vfxRoot.transform;

            // 1. Camera-following subtle ambient dust motes
            var camDust = CreateAmbientEmitter("VFX_Camera_AmbientDust", parent, Vector3.zero, particleMat,
                boxSize: new Vector3(14f, 9f, 0f), maxParticles: 36, rateOverTime: 6.5f,
                lifeMin: 4.5f, lifeMax: 7.5f, sizeMin: 0.025f, sizeMax: 0.052f,
                velMin: new Vector2(-0.08f, 0.04f), velMax: new Vector2(0.08f, 0.14f),
                colMin: new Color(0.68f, 0.82f, 0.96f, 0.10f), colMax: new Color(0.85f, 0.92f, 1f, 0.16f),
                sortingLayer: "Characters", sortingOrder: 30);
            cameraDustTransform = camDust.transform;

            // 2. MedBay: Pressurized O2 cylinder wispy leak + sterile dust under surgical lamp
            CreateAmbientEmitter("VFX_MedBay_O2LeakMist", parent, new Vector3(-11.8f, 25.0f, 0f), mistMat,
                boxSize: new Vector3(0.45f, 0.25f, 0f), maxParticles: 18, rateOverTime: 4.2f,
                lifeMin: 1.5f, lifeMax: 2.6f, sizeMin: 0.14f, sizeMax: 0.30f,
                velMin: new Vector2(-0.32f, 0.10f), velMax: new Vector2(-0.08f, 0.32f),
                colMin: new Color(0.75f, 0.92f, 1f, 0.05f), colMax: new Color(0.88f, 0.97f, 1f, 0.10f),
                sortingLayer: "Characters", sortingOrder: 18);

            CreateAmbientEmitter("VFX_MedBay_SterileDust", parent, new Vector3(-15.5f, 27.9f, 0f), particleMat,
                boxSize: new Vector3(6.0f, 4.2f, 0f), maxParticles: 22, rateOverTime: 3.5f,
                lifeMin: 3.8f, lifeMax: 6.2f, sizeMin: 0.025f, sizeMax: 0.05f,
                velMin: new Vector2(-0.05f, -0.03f), velMax: new Vector2(0.05f, 0.08f),
                colMin: new Color(0.76f, 0.94f, 1f, 0.10f), colMax: new Color(0.9f, 0.98f, 1f, 0.17f),
                sortingLayer: "Characters", sortingOrder: 20);

            // 3. Xeno-Bio Archive: Fine bioluminescent spores + void wisps + organic cryo mist
            CreateAmbientEmitter("VFX_XenoLab_BioSpores", parent, new Vector3(-15.3f, -47.8f, 0f), particleMat,
                boxSize: new Vector3(2.2f, 1.5f, 0f), maxParticles: 24, rateOverTime: 4.5f,
                lifeMin: 2.8f, lifeMax: 4.8f, sizeMin: 0.025f, sizeMax: 0.055f,
                velMin: new Vector2(-0.08f, 0.12f), velMax: new Vector2(0.08f, 0.28f),
                colMin: new Color(0.18f, 0.92f, 0.62f, 0.26f), colMax: new Color(0.28f, 0.85f, 1.0f, 0.42f),
                sortingLayer: "Characters", sortingOrder: 20);

            CreateAmbientEmitter("VFX_XenoLab_VoidWisps", parent, new Vector3(-10.5f, -47.8f, 0f), particleMat,
                boxSize: new Vector3(2.0f, 1.4f, 0f), maxParticles: 20, rateOverTime: 3.8f,
                lifeMin: 2.6f, lifeMax: 4.5f, sizeMin: 0.028f, sizeMax: 0.055f,
                velMin: new Vector2(-0.09f, 0.10f), velMax: new Vector2(0.09f, 0.26f),
                colMin: new Color(0.72f, 0.25f, 1.0f, 0.24f), colMax: new Color(0.88f, 0.45f, 1.0f, 0.40f),
                sortingLayer: "Characters", sortingOrder: 20);

            CreateAmbientEmitter("VFX_XenoLab_CryoVapor", parent, new Vector3(-13.0f, -46.8f, 0f), mistMat,
                boxSize: new Vector3(6.5f, 4.5f, 0f), maxParticles: 14, rateOverTime: 2.2f,
                lifeMin: 3.2f, lifeMax: 5.2f, sizeMin: 0.45f, sizeMax: 0.85f,
                velMin: new Vector2(-0.10f, -0.04f), velMax: new Vector2(0.10f, 0.06f),
                colMin: new Color(0.55f, 0.82f, 0.95f, 0.025f), colMax: new Color(0.70f, 0.90f, 1.0f, 0.055f),
                sortingLayer: "Floor", sortingOrder: 12);

            // 4. Airlock: Subtle wispy decon floor mist
            CreateAmbientEmitter("VFX_Airlock_DeconMist", parent, new Vector3(-0.5f, 13.0f, 0f), mistMat,
                boxSize: new Vector3(5.8f, 5.2f, 0f), maxParticles: 14, rateOverTime: 2.2f,
                lifeMin: 3.2f, lifeMax: 5.4f, sizeMin: 0.48f, sizeMax: 0.88f,
                velMin: new Vector2(-0.12f, -0.05f), velMax: new Vector2(0.12f, 0.08f),
                colMin: new Color(0.58f, 0.84f, 0.96f, 0.025f), colMax: new Color(0.72f, 0.90f, 1.0f, 0.055f),
                sortingLayer: "Floor", sortingOrder: 12);

            // 5. Mess Hall: Serving counter wispy steam + amber dust
            CreateAmbientEmitter("VFX_MessHall_ServingSteam", parent, new Vector3(-13.8f, -0.8f, 0f), mistMat,
                boxSize: new Vector3(2.8f, 0.4f, 0f), maxParticles: 14, rateOverTime: 2.6f,
                lifeMin: 2.0f, lifeMax: 3.5f, sizeMin: 0.22f, sizeMax: 0.45f,
                velMin: new Vector2(-0.04f, 0.14f), velMax: new Vector2(0.06f, 0.28f),
                colMin: new Color(0.95f, 0.86f, 0.72f, 0.035f), colMax: new Color(1.0f, 0.92f, 0.82f, 0.075f),
                sortingLayer: "Characters", sortingOrder: 18);

            CreateAmbientEmitter("VFX_MessHall_WarmDust", parent, new Vector3(-12.2f, -4.2f, 0f), particleMat,
                boxSize: new Vector3(7.5f, 5.5f, 0f), maxParticles: 20, rateOverTime: 3.2f,
                lifeMin: 4.0f, lifeMax: 6.5f, sizeMin: 0.025f, sizeMax: 0.052f,
                velMin: new Vector2(-0.05f, 0.02f), velMax: new Vector2(0.05f, 0.09f),
                colMin: new Color(1.0f, 0.80f, 0.48f, 0.10f), colMax: new Color(1.0f, 0.90f, 0.65f, 0.17f),
                sortingLayer: "Characters", sortingOrder: 20);

            // 6. Bedroom malfunctioning pod sparks + Crew Quarters cabin dust
            GameObject brokenPod = GameObject.Find("Prop_Bedroom_Sleep_Pod_Malfunction");
            Vector3 podPos = brokenPod != null ? brokenPod.transform.position : new Vector3(-14.2f, 13.5f, 0f);
            CreateAmbientEmitter("VFX_Bedroom_PodSparks", parent, podPos + new Vector3(0f, 0.15f, 0f), particleMat,
                boxSize: new Vector3(0.45f, 0.45f, 0f), maxParticles: 18, rateOverTime: 4.5f,
                lifeMin: 0.25f, lifeMax: 0.55f, sizeMin: 0.03f, sizeMax: 0.065f,
                velMin: new Vector2(-0.85f, -0.45f), velMax: new Vector2(0.85f, 0.95f),
                colMin: new Color(1.0f, 0.62f, 0.18f, 0.65f), colMax: new Color(1.0f, 0.92f, 0.55f, 0.95f),
                sortingLayer: "Characters", sortingOrder: 22);

            CreateAmbientEmitter("VFX_CrewQuarters_CabinDust", parent, new Vector3(0.0f, 42.9f, 0f), particleMat,
                boxSize: new Vector3(7.0f, 6.0f, 0f), maxParticles: 20, rateOverTime: 3.0f,
                lifeMin: 4.0f, lifeMax: 6.5f, sizeMin: 0.025f, sizeMax: 0.052f,
                velMin: new Vector2(-0.04f, 0.02f), velMax: new Vector2(0.06f, 0.09f),
                colMin: new Color(0.80f, 0.88f, 1.0f, 0.09f), colMax: new Color(0.95f, 0.95f, 1.0f, 0.16f),
                sortingLayer: "Characters", sortingOrder: 20);

            // 7. Console Alpha: Wispy coolant mist + subtle micro-sparks
            CreateAmbientEmitter("VFX_ConsoleAlpha_CoolantMist", parent, new Vector3(15.4f, 27.8f, 0f), mistMat,
                boxSize: new Vector3(6.0f, 5.0f, 0f), maxParticles: 14, rateOverTime: 2.2f,
                lifeMin: 3.2f, lifeMax: 5.0f, sizeMin: 0.40f, sizeMax: 0.72f,
                velMin: new Vector2(-0.08f, -0.04f), velMax: new Vector2(0.08f, 0.08f),
                colMin: new Color(0.45f, 0.82f, 0.95f, 0.025f), colMax: new Color(0.65f, 0.92f, 1.0f, 0.055f),
                sortingLayer: "Floor", sortingOrder: 12);

            CreateAmbientEmitter("VFX_ConsoleAlpha_Sparks", parent, new Vector3(15.4f, 27.8f, 0f), particleMat,
                boxSize: new Vector3(3.2f, 2.4f, 0f), maxParticles: 12, rateOverTime: 2.2f,
                lifeMin: 0.25f, lifeMax: 0.50f, sizeMin: 0.025f, sizeMax: 0.055f,
                velMin: new Vector2(-0.6f, -0.35f), velMax: new Vector2(0.6f, 0.75f),
                colMin: new Color(0.28f, 0.90f, 1.0f, 0.55f), colMax: new Color(0.90f, 0.98f, 1.0f, 0.90f),
                sortingLayer: "Characters", sortingOrder: 22);

            // 8. Reactor Core: 4 subtle corner coolant pod vapor emitters
            var reactorPods = new (string name, Vector3 pos)[]
            {
                ("VFX_ReactorCore_CornerVapor_NW", new Vector3(7.8f, -59.2f, 0f)),
                ("VFX_ReactorCore_CornerVapor_NE", new Vector3(18.2f, -59.2f, 0f)),
                ("VFX_ReactorCore_CornerVapor_SW", new Vector3(7.8f, -67.2f, 0f)),
                ("VFX_ReactorCore_CornerVapor_SE", new Vector3(18.2f, -67.2f, 0f))
            };
            for (int i = 0; i < reactorPods.Length; i++)
            {
                CreateAmbientEmitter(reactorPods[i].name, parent, reactorPods[i].pos, mistMat,
                    boxSize: new Vector3(1.1f, 0.6f, 0f), maxParticles: 10, rateOverTime: 2.0f,
                    lifeMin: 2.2f, lifeMax: 3.6f, sizeMin: 0.34f, sizeMax: 0.64f,
                    velMin: new Vector2(-0.08f, 0.14f), velMax: new Vector2(0.08f, 0.30f),
                    colMin: new Color(0.54f, 0.86f, 1.0f, 0.04f), colMax: new Color(0.76f, 0.94f, 1.0f, 0.09f),
                    sortingLayer: "Characters", sortingOrder: 18);
            }

            // 9. Airlock: Rising decon grate steam bursts
            CreateAmbientEmitter("VFX_Airlock_DeconSteamBurst", parent, new Vector3(0.0f, 10.65f, 0f), mistMat,
                boxSize: new Vector3(3.8f, 0.45f, 0f), maxParticles: 14, rateOverTime: 2.8f,
                lifeMin: 1.8f, lifeMax: 3.0f, sizeMin: 0.28f, sizeMax: 0.56f,
                velMin: new Vector2(-0.06f, 0.18f), velMax: new Vector2(0.06f, 0.38f),
                colMin: new Color(0.62f, 0.88f, 0.98f, 0.045f), colMax: new Color(0.82f, 0.95f, 1.0f, 0.095f),
                sortingLayer: "Characters", sortingOrder: 18);

            // 10. Node C: Broken catwalk rail intermittent electrical sparks
            CreateAmbientEmitter("VFX_NodeC_BrokenRailSparks", parent, new Vector3(-1.0f, -40.0f, 0f), particleMat,
                boxSize: new Vector3(0.35f, 0.40f, 0f), maxParticles: 16, rateOverTime: 3.6f,
                lifeMin: 0.22f, lifeMax: 0.48f, sizeMin: 0.028f, sizeMax: 0.060f,
                velMin: new Vector2(-0.75f, -0.55f), velMax: new Vector2(0.75f, 0.85f),
                colMin: new Color(1.0f, 0.66f, 0.22f, 0.68f), colMax: new Color(1.0f, 0.94f, 0.56f, 0.96f),
                sortingLayer: "Characters", sortingOrder: 22);
        }

        private static ParticleSystem CreateAmbientEmitter(
            string name,
            Transform parent,
            Vector3 position,
            Material material,
            Vector3 boxSize,
            int maxParticles,
            float rateOverTime,
            float lifeMin,
            float lifeMax,
            float sizeMin,
            float sizeMax,
            Vector2 velMin,
            Vector2 velMax,
            Color colMin,
            Color colMax,
            string sortingLayer,
            int sortingOrder)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = position;

            ParticleSystem ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.loop = true;
            main.playOnAwake = true;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.cullingMode = ParticleSystemCullingMode.Automatic;
            main.maxParticles = maxParticles;
            main.startLifetime = new ParticleSystem.MinMaxCurve(lifeMin, lifeMax);
            main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
            main.startSpeed = 0f;
            main.startColor = new ParticleSystem.MinMaxGradient(colMin, colMax);

            var emission = ps.emission;
            emission.enabled = true;
            emission.rateOverTime = rateOverTime;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = boxSize;

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(velMin.x, velMax.x);
            vel.y = new ParticleSystem.MinMaxCurve(velMin.y, velMax.y);
            vel.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            var colorOverLife = ps.colorOverLifetime;
            colorOverLife.enabled = true;
            Gradient g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(1f, 0.75f), new GradientAlphaKey(0f, 1f) });
            colorOverLife.color = new ParticleSystem.MinMaxGradient(g);

            ParticleSystemRenderer psr = go.GetComponent<ParticleSystemRenderer>();
            psr.sharedMaterial = material;
            psr.sortingLayerName = sortingLayer;
            psr.sortingOrder = sortingOrder;

            ps.Play();
            return ps;
        }

        private static void SyncCharacterShadows()
        {
            PlayerController[] players = FindObjectsByType<PlayerController>(FindObjectsInactive.Exclude);
            for (int i = 0; i < players.Length; i++)
            {
                if (players[i] == null) continue;
                if (players[i].GetComponent<CharacterContactShadow>() == null)
                {
                    players[i].gameObject.AddComponent<CharacterContactShadow>();
                }
                if (players[i].GetComponent<SurvivorHorrorFeedbackView>() == null)
                {
                    players[i].gameObject.AddComponent<SurvivorHorrorFeedbackView>();
                }
            }

            ShadeVisualView[] shades = FindObjectsByType<ShadeVisualView>(FindObjectsInactive.Exclude);
            for (int i = 0; i < shades.Length; i++)
            {
                if (shades[i] != null && shades[i].GetComponent<CharacterContactShadow>() == null)
                {
                    shades[i].gameObject.AddComponent<CharacterContactShadow>();
                }
            }
        }

        public static Sprite GetSoftOvalSprite()
        {
            if (sharedOvalSprite != null) return sharedOvalSprite;
            Texture2D tex = GetSoftOvalTexture();
            sharedOvalSprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), tex.width);
            sharedOvalSprite.hideFlags = HideFlags.HideAndDontSave;
            return sharedOvalSprite;
        }

        private static Texture2D GetSoftOvalTexture()
        {
            if (sharedSoftOvalTex != null) return sharedSoftOvalTex;

            const int w = 64;
            const int h = 64;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] px = new Color[w * h];
            for (int y = 0; y < h; y++)
            {
                float ny = (y + 0.5f) / h * 2f - 1f;
                for (int x = 0; x < w; x++)
                {
                    float nx = (x + 0.5f) / w * 2f - 1f;
                    float d = Mathf.Sqrt(nx * nx + ny * ny);
                    float a = Mathf.SmoothStep(1f, 0f, Mathf.Clamp01(d));
                    px[y * w + x] = new Color(1f, 1f, 1f, a * a);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            sharedSoftOvalTex = tex;
            return tex;
        }

        private static Texture2D GetSoftRadialTexture()
        {
            if (sharedSoftRadialTex != null) return sharedSoftRadialTex;

            const int size = 32;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) / size * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) / size * 2f - 1f;
                    float d = Mathf.Sqrt(nx * nx + ny * ny);
                    float a = Mathf.Clamp01(1f - d);
                    px[y * size + x] = new Color(1f, 1f, 1f, a * a);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            sharedSoftRadialTex = tex;
            return tex;
        }

        private static Texture2D GetSoftScuffTexture()
        {
            if (sharedScuffTex != null) return sharedScuffTex;

            const int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] px = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                float ny = (y + 0.5f) / size * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x + 0.5f) / size * 2f - 1f;
                    float dist = Mathf.Sqrt(nx * nx + ny * ny);
                    float radial = Mathf.SmoothStep(1f, 0f, Mathf.Clamp01(dist));
                    float noise = Mathf.PerlinNoise(x * 0.14f + 7.1f, y * 0.14f + 3.7f);
                    float a = radial * Mathf.Clamp01(noise * 1.35f - 0.15f);
                    px[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(px);
            tex.Apply(false, true);
            sharedScuffTex = tex;
            return tex;
        }

        private static void CreateMeshRendererObject(
            string name,
            Transform parent,
            List<Vector3> verts,
            List<Vector2> uvs,
            List<Color> colors,
            List<int> tris,
            Material material,
            string sortingLayer,
            int sortingOrder)
        {
            Mesh mesh = new Mesh
            {
                name = name + "_Mesh",
                indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16,
                hideFlags = HideFlags.HideAndDontSave
            };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetColors(colors);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();

            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.sortingLayerName = sortingLayer;
            mr.sortingOrder = sortingOrder;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        private static void AddAoQuad(
            List<Vector3> verts,
            List<Vector2> uvs,
            List<Color> colors,
            List<int> tris,
            Vector2 tl,
            Vector2 tr,
            Vector2 br,
            Vector2 bl,
            Color cTl,
            Color cTr,
            Color cBr,
            Color cBl)
        {
            int idx = verts.Count;
            verts.Add(new Vector3(tl.x, tl.y, 0f));
            verts.Add(new Vector3(tr.x, tr.y, 0f));
            verts.Add(new Vector3(br.x, br.y, 0f));
            verts.Add(new Vector3(bl.x, bl.y, 0f));

            uvs.Add(new Vector2(0f, 1f));
            uvs.Add(new Vector2(1f, 1f));
            uvs.Add(new Vector2(1f, 0f));
            uvs.Add(new Vector2(0f, 0f));

            colors.Add(cTl);
            colors.Add(cTr);
            colors.Add(cBr);
            colors.Add(cBl);

            tris.Add(idx);
            tris.Add(idx + 1);
            tris.Add(idx + 2);
            tris.Add(idx);
            tris.Add(idx + 2);
            tris.Add(idx + 3);
        }

        private static bool IsNearAny(Vector2 pos, List<Vector2> candidates, float maxDist)
        {
            float maxSqr = maxDist * maxDist;
            for (int i = 0; i < candidates.Count; i++)
            {
                if ((candidates[i] - pos).sqrMagnitude <= maxSqr)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool ContainsAny(string text, string[] tokens)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < tokens.Length; i++)
            {
                if (text.IndexOf(tokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Soft ground contact shadow attached to Survivors and The Shade.
    /// Syncs alpha directly with body SpriteRenderer so stealthed Shade never leaks a visible shadow.
    /// </summary>
    public sealed class CharacterContactShadow : MonoBehaviour
    {
        private SpriteRenderer bodyRenderer;
        private SpriteRenderer shadowRenderer;

        private void Awake()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                enabled = false;
                return;
            }

            FindBodyRenderer();
            EnsureShadowRenderer();
        }

        private void FindBodyRenderer()
        {
            SpriteRenderer[] renderers = GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                SpriteRenderer sr = renderers[i];
                if (sr == null) continue;
                string n = sr.gameObject.name;
                if (n == "Runtime_CharacterShadow" || n == "ShadeRedEyes" || n.Contains("Flashlight", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (sr.sortingLayerName == "Floor" || sr.sortingLayerName == "OverheadUI") continue;

                bodyRenderer = sr;
                break;
            }
        }

        private void EnsureShadowRenderer()
        {
            Transform existing = transform.Find("Runtime_CharacterShadow");
            GameObject go = existing != null ? existing.gameObject : new GameObject("Runtime_CharacterShadow");
            if (existing == null)
            {
                go.transform.SetParent(transform, false);
                go.transform.localPosition = new Vector3(0f, -0.32f, 0f);
                go.transform.localScale = new Vector3(0.72f, 0.32f, 1f);
            }

            shadowRenderer = go.GetComponent<SpriteRenderer>();
            if (shadowRenderer == null)
            {
                shadowRenderer = go.AddComponent<SpriteRenderer>();
            }
            shadowRenderer.sprite = FacilityGraphicsDirector.GetSoftOvalSprite();
            shadowRenderer.sortingLayerName = "Floor";
            shadowRenderer.sortingOrder = 14;
            shadowRenderer.color = new Color(0f, 0f, 0f, 0.45f);
        }

        private void LateUpdate()
        {
            if (shadowRenderer == null) return;
            if (bodyRenderer == null) FindBodyRenderer();

            if (bodyRenderer == null)
            {
                shadowRenderer.enabled = false;
                return;
            }

            float bodyAlpha = bodyRenderer.color.a;
            bool visible = bodyRenderer.enabled && bodyRenderer.gameObject.activeInHierarchy && bodyAlpha > 0.015f;
            shadowRenderer.enabled = visible;
            if (visible)
            {
                shadowRenderer.color = new Color(0f, 0f, 0f, bodyAlpha * 0.48f);
            }
        }
    }
}
