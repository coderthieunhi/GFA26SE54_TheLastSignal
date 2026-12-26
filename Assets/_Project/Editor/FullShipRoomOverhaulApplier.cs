#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TheLastSignal.Juice;
using TheLastSignal.Systems.Lighting;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

namespace TheLastSignal.EditorTools
{
    /// <summary>
    /// Idempotent visual overhaul applier for all 14 rooms + connecting corridors of USS Aethelwulf.
    /// Places purely visual decals, props, and curated Light2Ds under a single ShipRoomOverhaul_Root
    /// (zero Collider2D additions; zero gameplay/NavMesh mutation).
    /// </summary>
    public static class FullShipRoomOverhaulApplier
    {
        private const string RootName = "ShipRoomOverhaul_Root";
        private const string OverhaulSpritesDir = "Assets/_Project/Sprites/Environments/RoomOverhaul";
        private const string SubLevelPropsDir = "Assets/_Project/Sprites/Environments/SubLevel/Props";
        private const string SubLevelSignageDir = "Assets/_Project/Sprites/Environments/SubLevel/Signage";
        private const string VerifyOutputDir = "/Users/caodanh/.gemini/antigravity/brain/7d4d5ea3-dd1a-4a88-90ff-8413c8100df9/scratch/verify_rooms";

        [MenuItem("Tools/Facility/Apply Full Ship 14-Room Visual Overhaul", false, 115)]
        public static void ApplyFullShipOverhaul()
        {
            ConfigureOverhaulSpriteImporters();
            AssetDatabase.Refresh();

            GameObject existingRoot = GameObject.Find(RootName);
            if (existingRoot != null)
            {
                Undo.DestroyObjectImmediate(existingRoot);
            }

            GameObject root = new GameObject(RootName);
            Undo.RegisterCreatedObjectUndo(root, "Apply Full Ship 14-Room Visual Overhaul");

            FindFacilityTilemaps(out Tilemap floorTm, out Tilemap wallTm);

            // Wave 1 — P0 (Highest Visual Impact)
            BuildNodeC(CreateGroup(root.transform, "Room_11_NodeC"));
            BuildReactorCore(CreateGroup(root.transform, "Room_14_ReactorCore"));
            BuildXenoBioArchive(CreateGroup(root.transform, "Room_12_XenoBioArchive"));
            BuildNodeA(CreateGroup(root.transform, "Room_03_NodeA"));

            // Wave 2 — P1 (Full-Ship Visual Parity)
            BuildBedroomSafeRoom(CreateGroup(root.transform, "Room_05_BedroomSafeRoom"));
            BuildAirlock(CreateGroup(root.transform, "Room_06_Airlock"));
            BuildCrewQuarters(CreateGroup(root.transform, "Room_01_CrewQuarters"));
            BuildControlAlpha(CreateGroup(root.transform, "Room_04_ControlAlpha"));
            BuildRelaySubstation(CreateGroup(root.transform, "Room_13_RelaySubstation"));

            // Wave 3 — P2 (10/10 Polish & Corridors)
            BuildMedBay(CreateGroup(root.transform, "Room_02_MedBay"));
            BuildMessHall(CreateGroup(root.transform, "Room_07_MessHall"));
            BuildNodeB(CreateGroup(root.transform, "Room_08_NodeB"));
            BuildVentShaft(CreateGroup(root.transform, "Room_09_VentShaft"));
            BuildCargoHold(CreateGroup(root.transform, "Room_10_CargoHold"));
            BuildCorridors(CreateGroup(root.transform, "Corridors"), floorTm, wallTm);

            Scene active = SceneManager.GetActiveScene();
            if (active.IsValid())
            {
                EditorSceneManager.MarkSceneDirty(active);
            }

            Debug.Log($"<color=green>[FullShipRoomOverhaulApplier] Applied 14-room + corridors visual overhaul to '{active.name}' under '{RootName}'.</color>");
        }

        private static void ConfigureOverhaulSpriteImporters()
        {
            if (!Directory.Exists(OverhaulSpritesDir))
            {
                Debug.LogWarning($"[FullShipRoomOverhaulApplier] Missing sprite folder: {OverhaulSpritesDir}");
                return;
            }

            string[] files = Directory.GetFiles(OverhaulSpritesDir, "*.png");
            int updated = 0;

            for (int i = 0; i < files.Length; i++)
            {
                string assetPath = files[i].Replace('\\', '/');
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.Default);

                TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
                if (importer == null) continue;

                bool dirty = false;
                if (importer.textureType != TextureImporterType.Sprite)
                {
                    importer.textureType = TextureImporterType.Sprite;
                    dirty = true;
                }
                if (importer.spriteImportMode != SpriteImportMode.Single)
                {
                    importer.spriteImportMode = SpriteImportMode.Single;
                    dirty = true;
                }
                if (!Mathf.Approximately(importer.spritePixelsPerUnit, 32f))
                {
                    importer.spritePixelsPerUnit = 32f;
                    dirty = true;
                }
                if (importer.filterMode != FilterMode.Point)
                {
                    importer.filterMode = FilterMode.Point;
                    dirty = true;
                }
                if (importer.textureCompression != TextureImporterCompression.Uncompressed)
                {
                    importer.textureCompression = TextureImporterCompression.Uncompressed;
                    dirty = true;
                }
                if (importer.mipmapEnabled)
                {
                    importer.mipmapEnabled = false;
                    dirty = true;
                }
                if (!importer.alphaIsTransparency)
                {
                    importer.alphaIsTransparency = true;
                    dirty = true;
                }

                if (dirty)
                {
                    importer.SaveAndReimport();
                    updated++;
                }
            }

            if (updated > 0)
            {
                Debug.Log($"[FullShipRoomOverhaulApplier] Configured Sprite/Point/32PPU import settings on {updated} textures.");
            }
        }

        // ==================== WAVE 1 (P0) ====================

        private static void BuildNodeC(Transform parent)
        {
            // Keep only the crossroads hub decal if missing (Sector C1/C2, Scorch, Oil Leak, and 4 Struts already exist in scene)
            if (GameObject.Find("Decal_NodeC_Crossroads_Hub") == null)
            {
                SpawnIfMissing(parent, "Overhaul_NodeC_CrossroadsHub", $"{SubLevelPropsDir}/Decal_NodeC_Crossroads_Hub.png",
                    new Vector2(0.0f, -34.5f), Vector2.one, 0f, Color.white, "Floor", 2);
            }

            // Portal signage (skip if authored sign already exists in scene)
            if (GameObject.Find("Sign_NodeC") == null)
            {
                CreateDecal(parent, "Overhaul_Sign_NodeC", LoadSprite($"{SubLevelSignageDir}/Sign_SubLevel_NodeC.png"),
                    new Vector2(0.0f, -24.75f), Vector2.one, 0f, Color.white, "Obstacles", 6);
            }
            if (GameObject.Find("Sign_NodeC_East_Relay") == null)
            {
                CreateDecal(parent, "Overhaul_Sign_NodeC_EastRelay", LoadSprite($"{SubLevelSignageDir}/Sign_SubLevel_PowerRelay.png"),
                    new Vector2(4.9f, -32.85f), Vector2.one, 0f, Color.white, "Obstacles", 6);
            }
            if (GameObject.Find("Sign_NodeC_South_Reactor") == null)
            {
                CreateDecal(parent, "Overhaul_Sign_NodeC_SouthReactor", LoadSprite($"{SubLevelSignageDir}/Sign_SubLevel_ReactorCore.png"),
                    new Vector2(0.0f, -44.65f), Vector2.one, 0f, Color.white, "Obstacles", 6);
            }

            // Dramatic abyssal lighting (brings Node C from 2 to 7 lights)
            CreatePointLight(parent, "Overhaul_NodeC_AbyssGlow_NW", new Vector2(-2.2f, -30.5f),
                new Color(0.22f, 0.78f, 1.0f, 1f), 0.58f, 0.6f, 5.4f, 0.035f);
            CreatePointLight(parent, "Overhaul_NodeC_AbyssGlow_SE", new Vector2(2.2f, -39.0f),
                new Color(0.22f, 0.78f, 1.0f, 1f), 0.58f, 0.6f, 5.4f, 0.035f);
            CreatePointLight(parent, "Overhaul_NodeC_CrossroadsAmber", new Vector2(0.0f, -34.5f),
                new Color(1.0f, 0.68f, 0.26f, 1f), 0.56f, 0.5f, 4.8f, 0.03f);
            CreatePointLight(parent, "Overhaul_NodeC_BrokenRailSpark", new Vector2(-1.0f, -40.0f),
                new Color(1.0f, 0.78f, 0.32f, 1f), 0.48f, 0.25f, 2.6f, 0.02f);
            CreatePointLight(parent, "Overhaul_NodeC_EastSpurGuide", new Vector2(3.2f, -34.5f),
                new Color(0.38f, 0.80f, 0.96f, 1f), 0.40f, 0.4f, 3.6f, 0f);
        }

        private static void BuildReactorCore(Transform parent)
        {
            Color podCyan = new Color(0.34f, 0.78f, 1.0f, 1f);
            CreatePointLight(parent, "Overhaul_Reactor_PodRim_NW", new Vector2(7.8f, -59.2f), podCyan, 0.44f, 0.4f, 4.2f, 0.02f);
            CreatePointLight(parent, "Overhaul_Reactor_PodRim_NE", new Vector2(18.2f, -59.2f), podCyan, 0.44f, 0.4f, 4.2f, 0.02f);
            CreatePointLight(parent, "Overhaul_Reactor_PodRim_SW", new Vector2(7.8f, -67.2f), podCyan, 0.44f, 0.4f, 4.2f, 0.02f);
            CreatePointLight(parent, "Overhaul_Reactor_PodRim_SE", new Vector2(18.2f, -67.2f), podCyan, 0.44f, 0.4f, 4.2f, 0.02f);

            CreatePointLight(parent, "Overhaul_Reactor_SouthDeckRim", new Vector2(13.0f, -68.2f),
                new Color(0.32f, 0.90f, 0.86f, 1f), 0.42f, 0.4f, 3.8f, 0f);
            CreatePointLight(parent, "Overhaul_Reactor_NorthEntryWash", new Vector2(13.0f, -58.4f),
                new Color(1.0f, 0.42f, 0.26f, 1f), 0.40f, 0.35f, 3.6f, 0f);
        }

        private static void BuildXenoBioArchive(Transform parent)
        {
            Sprite trail = LoadOverhaulSprite("Decal_Xeno_BreachTrail.png");
            CreateDecal(parent, "Overhaul_Xeno_BreachTrail_Main", trail,
                new Vector2(-14.2f, -48.9f), new Vector2(0.62f, 0.62f), 10f, new Color(0.35f, 0.96f, 0.58f, 0.48f), "Floor", 3);
            CreateDecal(parent, "Overhaul_Xeno_BreachTrail_East", trail,
                new Vector2(-11.4f, -46.2f), new Vector2(0.52f, 0.52f), -14f, new Color(0.30f, 0.90f, 0.54f, 0.36f), "Floor", 3);

            CreatePointLight(parent, "Overhaul_Xeno_BreachSpillGlow", new Vector2(-14.6f, -48.6f),
                new Color(0.20f, 0.96f, 0.55f, 1f), 0.62f, 0.45f, 4.0f, 0.03f);
            CreatePointLight(parent, "Overhaul_Xeno_GlassboardAlert", new Vector2(-13.0f, -42.0f),
                new Color(1.0f, 0.24f, 0.22f, 1f), 0.50f, 0.35f, 3.4f, 0.025f);
            CreatePointLight(parent, "Overhaul_Xeno_CrossRailUplight", new Vector2(-13.0f, -46.4f),
                new Color(0.36f, 0.72f, 0.94f, 1f), 0.36f, 0.6f, 5.0f, 0f);
            CreatePointLight(parent, "Overhaul_Xeno_EastDoorFill", new Vector2(-7.8f, -45.6f),
                new Color(0.40f, 0.82f, 0.96f, 1f), 0.42f, 0.4f, 3.8f, 0f);
        }

        private static void BuildNodeA(Transform parent)
        {
            CreateDecal(parent, "Overhaul_NodeA_CenterRing", LoadOverhaulSprite("Decal_NodeA_CenterRing.png"),
                new Vector2(0.0f, 28.0f), new Vector2(1.05f, 1.05f), 0f, new Color(0.85f, 0.92f, 1.0f, 0.62f), "Floor", 2);

            Sprite stripeV = LoadOverhaulSprite("Decal_Floor_GuideStripe_V.png");
            Sprite stripeH = LoadOverhaulSprite("Decal_Floor_GuideStripe_H.png");
            Vector2 vScale = new Vector2(0.76f, 1.0f);
            Vector2 hScale = new Vector2(1.0f, 0.76f);

            // North -> Crew Quarters (warm white)
            Color crewCol = new Color(0.92f, 0.88f, 0.78f, 0.40f);
            CreateDecal(parent, "Overhaul_NodeA_Stripe_N0", stripeV, new Vector2(0.0f, 30.4f), vScale, 0f, crewCol, "Floor", 2);
            CreateDecal(parent, "Overhaul_NodeA_Stripe_N1", stripeV, new Vector2(0.0f, 32.1f), vScale, 0f, crewCol, "Floor", 2);

            // South -> Airlock (amber-red)
            Color airlockCol = new Color(0.96f, 0.42f, 0.26f, 0.40f);
            CreateDecal(parent, "Overhaul_NodeA_Stripe_S0", stripeV, new Vector2(0.0f, 25.6f), vScale, 0f, airlockCol, "Floor", 2);
            CreateDecal(parent, "Overhaul_NodeA_Stripe_S1", stripeV, new Vector2(0.0f, 23.9f), vScale, 0f, airlockCol, "Floor", 2);

            // West -> MedBay (sterile cyan)
            Color medCol = new Color(0.30f, 0.88f, 0.98f, 0.40f);
            CreateDecal(parent, "Overhaul_NodeA_Stripe_W0", stripeH, new Vector2(-2.5f, 28.0f), hScale, 0f, medCol, "Floor", 2);
            CreateDecal(parent, "Overhaul_NodeA_Stripe_W1", stripeH, new Vector2(-4.2f, 28.0f), hScale, 0f, medCol, "Floor", 2);

            // East -> Console Alpha (emerald)
            Color alphaCol = new Color(0.26f, 0.94f, 0.62f, 0.40f);
            CreateDecal(parent, "Overhaul_NodeA_Stripe_E0", stripeH, new Vector2(2.5f, 28.0f), hScale, 0f, alphaCol, "Floor", 2);
            CreateDecal(parent, "Overhaul_NodeA_Stripe_E1", stripeH, new Vector2(4.2f, 28.0f), hScale, 0f, alphaCol, "Floor", 2);

            CreatePointLight(parent, "Overhaul_NodeA_DamagedPanelSE", new Vector2(2.6f, 25.4f),
                new Color(1.0f, 0.58f, 0.20f, 1f), 0.45f, 0.25f, 2.8f, 0f);
            CreatePointLight(parent, "Overhaul_NodeA_SignageWash_W", new Vector2(-4.8f, 28.6f),
                new Color(0.38f, 0.80f, 0.98f, 1f), 0.32f, 0.35f, 3.2f, 0f);
        }

        // ==================== WAVE 2 (P1) ====================

        private static void BuildBedroomSafeRoom(Transform parent)
        {
            // Render cleanly above Tabletop/Pedestal (Characters: -1212) while staying compact inside the octagonal table
            CreateDecal(parent, "Overhaul_Bedroom_HoloTableRing", LoadOverhaulSprite("Decal_SafeZone_HoloRing.png"),
                new Vector2(-16.5f, 13.0f), new Vector2(0.36f, 0.36f), 0f, new Color(0.32f, 0.96f, 0.82f, 0.82f), "Characters", -1205);

            CreateDecal(parent, "Overhaul_Bedroom_ExtractStripe", LoadOverhaulSprite("Decal_Floor_GuideStripe_H.png"),
                new Vector2(-13.8f, 13.0f), Vector2.one, 0f, new Color(0.28f, 0.92f, 0.68f, 0.55f), "Floor", 2);

            CreatePointLight(parent, "Overhaul_Bedroom_TableHoloLight", new Vector2(-16.5f, 13.0f),
                new Color(0.34f, 0.92f, 0.84f, 1f), 0.50f, 0.4f, 3.6f, 0.025f);
            CreatePointLight(parent, "Overhaul_Bedroom_DamagedPodPulse", new Vector2(-19.00f, 14.85f),
                new Color(1.0f, 0.20f, 0.18f, 1f), 0.58f, 0.25f, 2.8f, 0.02f);
        }

        private static void BuildAirlock(Transform parent)
        {
            // Render cleanly on top of Airlock_Prop_Radar_CRT (Characters: -1422)
            CreateDecal(parent, "Overhaul_Airlock_RadarSweep", LoadOverhaulSprite("Decal_RadarSweep_Wedge.png"),
                new Vector2(0.00f, 14.92f), new Vector2(0.24f, 0.24f), 0f, new Color(0.24f, 1.0f, 0.58f, 0.72f), "Characters", -1410);

            Sprite chevron = LoadOverhaulSprite("Decal_Airlock_ChevronLED.png");
            float[] chevronXs = { -1.55f, -2.35f, -3.15f, -3.95f };
            for (int i = 0; i < chevronXs.Length; i++)
            {
                CreateDecal(parent, $"Overhaul_Airlock_ExitChevron_{i}", chevron,
                    new Vector2(chevronXs[i], 13.0f), new Vector2(0.55f, 0.55f), 0f, new Color(0.25f, 0.92f, 1.0f, 0.55f), "Floor", 4);
            }

            CreateDecal(parent, "Overhaul_Airlock_AbandonedHelmet", LoadOverhaulSprite("Prop_Airlock_AbandonedHelmet.png"),
                new Vector2(-2.15f, 15.05f), new Vector2(0.76f, 0.76f), -12f, Color.white, "Floor", 6);

            CreatePointLight(parent, "Overhaul_Airlock_GrateUplight_W", new Vector2(-1.05f, 10.65f),
                new Color(0.35f, 0.84f, 0.98f, 1f), 0.34f, 0.25f, 2.8f, 0f);
            CreatePointLight(parent, "Overhaul_Airlock_GrateUplight_E", new Vector2(1.05f, 10.65f),
                new Color(0.35f, 0.84f, 0.98f, 1f), 0.34f, 0.25f, 2.8f, 0f);
        }

        private static void BuildCrewQuarters(Transform parent)
        {
            Sprite spill = LoadOverhaulSprite("Decal_Crew_CoffeeSpill_Logs.png");
            CreateDecal(parent, "Overhaul_Crew_CoffeeSpill_SW", spill,
                new Vector2(-1.75f, 42.15f), new Vector2(0.85f, 0.85f), 14f, Color.white, "Floor", 3);
            CreateDecal(parent, "Overhaul_Crew_Logs_NE", spill,
                new Vector2(1.95f, 43.65f), new Vector2(0.68f, 0.68f), -115f, new Color(0.9f, 0.9f, 0.9f, 0.85f), "Floor", 3);

            CreatePointLight(parent, "Overhaul_Crew_VendingFlicker", new Vector2(-2.60f, 47.05f),
                new Color(0.30f, 0.90f, 1.0f, 1f), 0.52f, 0.30f, 3.2f, 0.025f);
            CreatePointLight(parent, "Overhaul_Crew_TableWarmRim", new Vector2(0.0f, 43.0f),
                new Color(1.0f, 0.82f, 0.56f, 1f), 0.36f, 0.45f, 4.2f, 0f);
        }

        private static void BuildControlAlpha(Transform parent)
        {
            Sprite conduitV = LoadOverhaulSprite("Decal_Alpha_DataConduit_V.png");
            Sprite conduitH = LoadOverhaulSprite("Decal_Alpha_DataConduit_H.png");
            Color fiberTint = new Color(0.32f, 0.96f, 0.72f, 0.72f);

            CreateDecal(parent, "Overhaul_Alpha_Conduit_N", conduitV, new Vector2(15.5f, 30.8f), Vector2.one, 0f, fiberTint, "Floor", 2);
            CreateDecal(parent, "Overhaul_Alpha_Conduit_S", conduitV, new Vector2(15.5f, 26.2f), Vector2.one, 0f, fiberTint, "Floor", 2);
            CreateDecal(parent, "Overhaul_Alpha_Conduit_NW", conduitH, new Vector2(13.8f, 31.3f), Vector2.one, 0f, fiberTint, "Floor", 2);
            CreateDecal(parent, "Overhaul_Alpha_Conduit_NE", conduitH, new Vector2(17.2f, 31.3f), Vector2.one, 0f, fiberTint, "Floor", 2);
            CreateDecal(parent, "Overhaul_Alpha_Conduit_SW", conduitH, new Vector2(14.2f, 25.5f), Vector2.one, 0f, fiberTint, "Floor", 2);
            CreateDecal(parent, "Overhaul_Alpha_Conduit_Aux", conduitH, new Vector2(18.0f, 28.1f), Vector2.one, 0f, fiberTint, "Floor", 2);

            CreateDecal(parent, "Overhaul_Alpha_Printouts_Coffee", LoadOverhaulSprite("Decal_Alpha_Printouts_Coffee.png"),
                new Vector2(19.45f, 27.65f), new Vector2(0.80f, 0.80f), 0f, Color.white, "Floor", 3);

            CreatePointLight(parent, "Overhaul_Alpha_NorthRacksGlow", new Vector2(15.5f, 32.0f),
                new Color(0.22f, 0.92f, 0.68f, 1f), 0.42f, 0.45f, 4.4f, 0f);
            CreatePointLight(parent, "Overhaul_Alpha_SouthRacksGlow", new Vector2(15.0f, 24.8f),
                new Color(0.22f, 0.86f, 0.76f, 1f), 0.38f, 0.45f, 4.2f, 0f);
        }

        private static void BuildRelaySubstation(Transform parent)
        {
            CreateDecal(parent, "Overhaul_Relay_ScorchHazard", LoadOverhaulSprite("Decal_Relay_ScorchHazard.png"),
                new Vector2(12.5f, -46.5f), new Vector2(1.05f, 1.05f), 0f, new Color(0.95f, 0.95f, 0.95f, 0.50f), "Floor", 2);

            CreatePointLight(parent, "Overhaul_Relay_DynamoRim", new Vector2(12.5f, -42.5f),
                new Color(1.0f, 0.66f, 0.24f, 1f), 0.46f, 0.5f, 4.8f, 0f);
            CreatePointLight(parent, "Overhaul_Relay_TransformerRim", new Vector2(10.2f, -49.2f),
                new Color(0.34f, 0.76f, 1.0f, 1f), 0.48f, 0.4f, 3.8f, 0f);
            CreatePointLight(parent, "Overhaul_Relay_BatteryRim", new Vector2(17.2f, -50.4f),
                new Color(1.0f, 0.52f, 0.24f, 1f), 0.44f, 0.4f, 4.0f, 0f);
            CreatePointLight(parent, "Overhaul_Relay_ArcFlashLight", new Vector2(12.5f, -45.2f),
                new Color(0.58f, 0.76f, 1.0f, 1f), 0.0f, 0.5f, 5.4f, 0f);
        }

        // ==================== WAVE 3 (P2) ====================

        private static void BuildMedBay(Transform parent)
        {
            CreateDecal(parent, "Overhaul_MedBay_EkgWave", LoadOverhaulSprite("Decal_EKG_Waveform.png"),
                new Vector2(-11.60f, 30.80f), new Vector2(0.22f, 0.22f), 0f, new Color(0.22f, 1.0f, 0.56f, 0.85f), "Obstacles", 14);
            CreatePointLight(parent, "Overhaul_MedBay_CabinetBiolum", new Vector2(-18.55f, 30.65f),
                new Color(0.28f, 0.92f, 0.88f, 1f), 0.34f, 0.30f, 2.6f, 0f);
        }

        private static void BuildMessHall(Transform parent)
        {
            Sprite clutter = LoadOverhaulSprite("Decal_MessHall_FoodClutter.png");
            // Above Obstacle_MH_Table_R3_C1 (Characters: 598) and Obstacle_MH_Table_R1_C2 (Characters: 288)
            CreateDecal(parent, "Overhaul_MessHall_Tray_SW", clutter,
                new Vector2(-16.70f, -5.48f), new Vector2(0.56f, 0.56f), 6f, Color.white, "Characters", 605);
            CreateDecal(parent, "Overhaul_MessHall_Tray_NE", clutter,
                new Vector2(-14.05f, -2.38f), new Vector2(0.56f, 0.56f), -8f, Color.white, "Characters", 295);

            CreatePointLight(parent, "Overhaul_MessHall_BloodTableFlicker", new Vector2(-14.7f, -6.2f),
                new Color(1.0f, 0.70f, 0.34f, 1f), 0.46f, 0.35f, 3.8f, 0f);
        }

        private static void BuildNodeB(Transform parent)
        {
            // Keep Light_NodeB_RedNeonStrip_* untouched; add Meltdown-reactive crimson beacons (intensity 0 normally)
            Color crimson = new Color(1.0f, 0.14f, 0.16f, 1f);
            CreatePointLight(parent, "Overhaul_NodeB_MeltdownBeacon_N", new Vector2(0.0f, 1.6f), crimson, 0.0f, 0.6f, 6.2f, 0.035f);
            CreatePointLight(parent, "Overhaul_NodeB_MeltdownBeacon_S", new Vector2(0.0f, -7.2f), crimson, 0.0f, 0.6f, 6.2f, 0.035f);
        }

        private static void BuildVentShaft(Transform parent)
        {
            CreatePointLight(parent, "Overhaul_VentShaft_FanBacklight", new Vector2(16.50f, -0.80f),
                new Color(0.52f, 0.82f, 1.0f, 1f), 0.74f, 0.6f, 4.8f, 0.03f);
            CreatePointLight(parent, "Overhaul_VentShaft_DroppedFlashlightLight", new Vector2(17.65f, -4.65f),
                new Color(1.0f, 0.90f, 0.70f, 1f), 0.72f, 0.35f, 4.2f, 0.025f);
            CreatePointLight(parent, "Overhaul_VentShaft_BulkheadFill_W", new Vector2(12.6f, -4.5f),
                new Color(1.0f, 0.66f, 0.32f, 1f), 0.42f, 0.4f, 4.4f, 0f);
            CreatePointLight(parent, "Overhaul_VentShaft_BulkheadFill_S", new Vector2(16.6f, -7.5f),
                new Color(1.0f, 0.66f, 0.32f, 1f), 0.56f, 0.4f, 4.4f, 0f);
        }

        private static void BuildCargoHold(Transform parent)
        {
            // Widen the tight 0.84u horizontal gap between Decor_Right_Small_Metal_Crate (3.50) and Obstacle_CargoHold_Shelf_East (5.20) to ~1.19u
            GameObject crate = GameObject.Find("Decor_Right_Small_Metal_Crate");
            if (crate != null && crate.transform.position.x > 3.20f)
            {
                Undo.RecordObject(crate.transform, "Widen Cargo Hold East Crate Gap");
                crate.transform.position = new Vector3(3.15f, -16.50f, crate.transform.position.z);
                EditorUtility.SetDirty(crate.transform);
            }

            Color amber = new Color(1.0f, 0.70f, 0.36f, 1f);
            CreatePointLight(parent, "Overhaul_Cargo_WestWingUplight", new Vector2(-5.2f, -18.4f), amber, 0.48f, 0.5f, 4.8f, 0f);
            CreatePointLight(parent, "Overhaul_Cargo_EastWingUplight", new Vector2(4.4f, -18.4f), amber, 0.48f, 0.5f, 4.8f, 0f);
            CreatePointLight(parent, "Overhaul_Cargo_BreachIchorGlow", new Vector2(4.4f, -22.2f),
                new Color(0.22f, 0.90f, 0.56f, 1f), 0.42f, 0.3f, 3.0f, 0.02f);

            CreateDecal(parent, "Overhaul_Cargo_BreachTrail", LoadOverhaulSprite("Decal_Xeno_BreachTrail.png"),
                new Vector2(3.8f, -22.2f), new Vector2(0.75f, 0.75f), 155f, new Color(0.36f, 0.92f, 0.56f, 0.62f), "Floor", 3);
        }

        private static void BuildCorridors(Transform parent, Tilemap floorTm, Tilemap wallTm)
        {
            TryCreateFloorDecal(parent, floorTm, wallTm, "Overhaul_Corridor_Stencil_Deck01",
                LoadOverhaulSprite("Decal_DeckStencil_01.png"), new Vector2(0.0f, 35.0f), Vector2.one, 0f,
                new Color(0.85f, 0.90f, 0.95f, 0.58f), "Floor", 2);

            TryCreateFloorDecal(parent, floorTm, wallTm, "Overhaul_Corridor_Stencil_Deck02_W",
                LoadOverhaulSprite("Decal_DeckStencil_02.png"), new Vector2(-23.2f, 13.0f), Vector2.one, 90f,
                new Color(0.82f, 0.90f, 0.96f, 0.42f), "Floor", 2);

            TryCreateFloorDecal(parent, floorTm, wallTm, "Overhaul_Corridor_Stencil_Deck02_E",
                LoadOverhaulSprite("Decal_DeckStencil_02.png"), new Vector2(15.5f, 13.0f), Vector2.one, -90f,
                new Color(0.82f, 0.90f, 0.96f, 0.42f), "Floor", 2);

            TryCreateFloorDecal(parent, floorTm, wallTm, "Overhaul_Corridor_Stencil_SubLevel",
                LoadOverhaulSprite("Decal_DeckStencil_Sub.png"), new Vector2(0.0f, -46.5f), Vector2.one, 0f,
                new Color(0.96f, 0.66f, 0.32f, 0.65f), "Floor", 2);

            Sprite stripeV = LoadOverhaulSprite("Decal_Floor_GuideStripe_V.png");
            TryCreateFloorDecal(parent, floorTm, wallTm, "Overhaul_Corridor_SpineStripe_W",
                stripeV, new Vector2(-23.2f, 20.5f), Vector2.one, 0f, new Color(0.30f, 0.88f, 0.98f, 0.50f), "Floor", 2);
            TryCreateFloorDecal(parent, floorTm, wallTm, "Overhaul_Corridor_SpineStripe_E",
                stripeV, new Vector2(15.5f, 20.5f), Vector2.one, 0f, new Color(0.26f, 0.94f, 0.62f, 0.50f), "Floor", 2);
        }

        // ==================== VERIFICATION CAPTURE ====================

        [MenuItem("Tools/Facility/Capture All 14 Rooms Verification Preview", false, 116)]
        public static void CaptureAll14RoomsPreview()
        {
            Directory.CreateDirectory(VerifyOutputDir);

            AmbientDarknessPass.ApplyToCurrentScene();
            FacilityGraphicsDirector director = FacilityGraphicsDirector.GetOrCreate();
            director?.ApplyToCurrentScene();
            FacilityPropAnimator propAnim = UnityEngine.Object.FindAnyObjectByType<FacilityPropAnimator>();
            propAnim?.PrewarmForPreview(1.75f);

            VolumeProfile defaultVol = AssetDatabase.LoadAssetAtPath<VolumeProfile>("Assets/Settings/DefaultVolumeProfile.asset");
            GameObject tempVolGo = new GameObject("TempPreviewPostFxVolume");
            Volume tempVol = tempVolGo.AddComponent<Volume>();
            tempVol.isGlobal = true;
            tempVol.priority = 100f;
            tempVol.sharedProfile = defaultVol;

            GameObject camObj = new GameObject("TempVerify14CaptureCamera");
            Camera cam = camObj.AddComponent<Camera>();
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.01f, 0.015f, 0.025f, 1f);
            UniversalAdditionalCameraData urpCam = camObj.AddComponent<UniversalAdditionalCameraData>();
            urpCam.renderPostProcessing = true;

            var shots = new (string file, Vector2 pos, float orthoSize)[]
            {
                ("01_crewquarters.png", new Vector2(0.0f, 43.0f), 5.6f),
                ("02_medbay.png", new Vector2(-15.5f, 27.8f), 4.6f),
                ("03_nodea.png", new Vector2(0.0f, 28.0f), 5.2f),
                ("04_controlalpha.png", new Vector2(15.5f, 28.5f), 5.2f),
                ("05_bedroom_saferoom.png", new Vector2(-16.5f, 13.0f), 4.8f),
                ("06_airlock.png", new Vector2(0.0f, 13.0f), 4.8f),
                ("07_messhall.png", new Vector2(-12.2f, -4.0f), 5.0f),
                ("08_nodeb.png", new Vector2(0.0f, -2.8f), 5.8f),
                ("09_ventshaft.png", new Vector2(15.2f, -4.2f), 5.2f),
                ("10_cargohold.png", new Vector2(-0.5f, -19.0f), 5.6f),
                ("11_nodec.png", new Vector2(0.0f, -34.5f), 6.2f),
                ("12_xenobioarchive.png", new Vector2(-13.0f, -46.8f), 5.2f),
                ("13_relaysubstation.png", new Vector2(12.5f, -46.5f), 5.6f),
                ("14_reactorcore.png", new Vector2(13.0f, -63.15f), 6.2f),
            };

            const int width = 1280;
            const int height = 720;
            RenderTexture rt = new RenderTexture(width, height, 24, RenderTextureFormat.Default);
            cam.targetTexture = rt;

            try
            {
                MethodInfo mUpdateMesh = typeof(Light2D).GetMethod("UpdateMesh", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo mUpdateBounds = typeof(Light2D).GetMethod("UpdateBoundingSphere", BindingFlags.Instance | BindingFlags.NonPublic);
                Light2D[] sceneLights = UnityEngine.Object.FindObjectsByType<Light2D>(FindObjectsInactive.Include);
                for (int i = 0; i < sceneLights.Length; i++)
                {
                    if (sceneLights[i] == null) continue;
                    mUpdateMesh?.Invoke(sceneLights[i], new object[] { true });
                    mUpdateBounds?.Invoke(sceneLights[i], null);
                }

                ParticleSystem[] particles = UnityEngine.Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Exclude);
                for (int i = 0; i < particles.Length; i++)
                {
                    if (particles[i] != null)
                    {
                        particles[i].Simulate(2.5f, true, true);
                    }
                }

                for (int i = 0; i < shots.Length; i++)
                {
                    var s = shots[i];
                    cam.orthographicSize = s.orthoSize;
                    cam.transform.position = new Vector3(s.pos.x, s.pos.y, -10f);

                    VolumeManager.instance.Update(cam.transform, 1);
                    cam.Render();
                    RenderTexture.active = rt;
                    Texture2D tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    tex.Apply();
                    File.WriteAllBytes(Path.Combine(VerifyOutputDir, s.file), tex.EncodeToPNG());
                    UnityEngine.Object.DestroyImmediate(tex);
                }
            }
            finally
            {
                cam.targetTexture = null;
                RenderTexture.active = null;
                UnityEngine.Object.DestroyImmediate(rt);
                UnityEngine.Object.DestroyImmediate(camObj);
                UnityEngine.Object.DestroyImmediate(tempVolGo);
                if (director != null)
                {
                    UnityEngine.Object.DestroyImmediate(director.gameObject);
                }

                string scenePath = SceneManager.GetActiveScene().path;
                if (!string.IsNullOrEmpty(scenePath))
                {
                    EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                }
            }

            Debug.Log($"<color=green>[FullShipRoomOverhaulApplier] Captured all 14 rooms to '{VerifyOutputDir}'.</color>");
        }

        // ==================== HELPERS ====================

        private static Transform CreateGroup(Transform parent, string name)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.transform;
        }

        private static Sprite LoadOverhaulSprite(string fileName)
        {
            return LoadSprite($"{OverhaulSpritesDir}/{fileName}");
        }

        private static Sprite LoadSprite(string assetPath)
        {
            Sprite s = AssetDatabase.LoadAssetAtPath<Sprite>(assetPath);
            if (s == null)
            {
                Debug.LogWarning($"[FullShipRoomOverhaulApplier] Could not load Sprite at '{assetPath}'.");
            }
            return s;
        }

        private static void SpawnIfMissing(
            Transform parent,
            string name,
            string assetPath,
            Vector2 pos,
            Vector2 scale,
            float rotDeg,
            Color tint,
            string sortingLayer,
            int sortingOrder)
        {
            if (GameObject.Find(name) != null) return;
            Sprite s = LoadSprite(assetPath);
            if (s == null) return;
            CreateDecal(parent, name, s, pos, scale, rotDeg, tint, sortingLayer, sortingOrder);
        }

        private static GameObject CreateDecal(
            Transform parent,
            string name,
            Sprite sprite,
            Vector2 pos,
            Vector2 scale,
            float rotDeg,
            Color tint,
            string sortingLayer,
            int sortingOrder)
        {
            if (sprite == null) return null;

            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(pos.x, pos.y, 0f);
            go.transform.rotation = Quaternion.Euler(0f, 0f, rotDeg);
            go.transform.localScale = new Vector3(scale.x, scale.y, 1f);

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;
            sr.color = tint;
            sr.sortingLayerName = sortingLayer;
            sr.sortingOrder = sortingOrder;
            return go;
        }

        private static void TryCreateFloorDecal(
            Transform parent,
            Tilemap floorTm,
            Tilemap wallTm,
            string name,
            Sprite sprite,
            Vector2 pos,
            Vector2 scale,
            float rotDeg,
            Color tint,
            string sortingLayer,
            int sortingOrder)
        {
            if (floorTm != null && !HasValidFloor(floorTm, wallTm, pos))
            {
                return;
            }
            CreateDecal(parent, name, sprite, pos, scale, rotDeg, tint, sortingLayer, sortingOrder);
        }

        private static void CreatePointLight(
            Transform parent,
            string name,
            Vector2 pos,
            Color color,
            float intensity,
            float innerR,
            float outerR,
            float volIntensity = 0f,
            bool shadows = false)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(pos.x, pos.y, 0f);

            Light2D light = go.AddComponent<Light2D>();
            light.lightType = Light2D.LightType.Point;
            light.color = color;
            light.intensity = intensity;
            light.pointLightInnerRadius = innerR;
            light.pointLightOuterRadius = outerR;
            light.falloffIntensity = 0.58f;
            light.shadowsEnabled = shadows;
            if (volIntensity > 0.001f)
            {
                light.volumetricEnabled = true;
                light.volumeIntensity = volIntensity;
            }
        }

        private static void FindFacilityTilemaps(out Tilemap floorTm, out Tilemap wallTm)
        {
            floorTm = null;
            wallTm = null;
            Tilemap[] tilemaps = UnityEngine.Object.FindObjectsByType<Tilemap>(FindObjectsInactive.Exclude);
            for (int i = 0; i < tilemaps.Length; i++)
            {
                if (tilemaps[i] == null) continue;
                if (tilemaps[i].gameObject.name == "Floor_Tilemap") floorTm = tilemaps[i];
                else if (tilemaps[i].gameObject.name == "Wall_Tilemap") wallTm = tilemaps[i];
            }
        }

        private static bool HasValidFloor(Tilemap floorTm, Tilemap wallTm, Vector2 pos)
        {
            Vector3Int cell = floorTm.WorldToCell(pos);
            if (!floorTm.HasTile(cell)) return false;
            if (wallTm != null && wallTm.HasTile(cell)) return false;
            return true;
        }
    }
}
#endif
