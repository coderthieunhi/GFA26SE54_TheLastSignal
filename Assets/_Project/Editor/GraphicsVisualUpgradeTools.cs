#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using TheLastSignal.Juice;
using TheLastSignal.Systems.Lighting;
using TheLastSignal.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace TheLastSignal.EditorTools
{
    public static class GraphicsVisualUpgradeTools
    {
        private static readonly string[] HeroNormalMapLights =
        {
            "Light_MedBay_Ceiling_West",
            "Light_MedBay_Surgical_Lamp",
            "Light_Lab_Ambient_CeilingWash",
            "Light_MH_Ceiling_West",
            "Light_Airlock_Ambient",
            "Light_CargoHold_Bay_North",
            "Light_ConsoleAlpha_Ceiling_0",
            "VP_Light_Flashlight_Beam",
            "Light_ReactorCore_Abyss_Cherenkov"
        };

        [MenuItem("Tools/Facility/Apply Hero Light Normal Maps & Save", false, 110)]
        public static int ApplyHeroLightNormalMapsAndSave()
        {
            var targets = new HashSet<string>(HeroNormalMapLights, StringComparer.Ordinal);
            Light2D[] allLights = UnityEngine.Object.FindObjectsByType<Light2D>(FindObjectsInactive.Include);
            int updated = 0;

            for (int i = 0; i < allLights.Length; i++)
            {
                Light2D light = allLights[i];
                if (light == null || !targets.Contains(light.gameObject.name)) continue;

                SerializedObject so = new SerializedObject(light);
                SerializedProperty qualityProp = so.FindProperty("m_NormalMapQuality");
                SerializedProperty distProp = so.FindProperty("m_NormalMapDistance");
                SerializedProperty legacyProp = so.FindProperty("m_UseNormalMap");

                bool changed = false;
                if (qualityProp != null && qualityProp.intValue != 0)
                {
                    qualityProp.intValue = 0; // Fast
                    changed = true;
                }
                if (distProp != null && !Mathf.Approximately(distProp.floatValue, 0.85f))
                {
                    distProp.floatValue = 0.85f;
                    changed = true;
                }
                if (legacyProp != null && !legacyProp.boolValue)
                {
                    legacyProp.boolValue = true;
                    changed = true;
                }

                if (changed)
                {
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(light);
                    updated++;
                }
            }

            Scene active = SceneManager.GetActiveScene();
            if (active.IsValid())
            {
                EditorSceneManager.MarkSceneDirty(active);
                EditorSceneManager.SaveScene(active);
            }

            Debug.Log($"[GraphicsVisualUpgradeTools] Updated NormalMap Fast on {updated} hero Light2Ds and saved scene '{active.path}'.");
            return updated;
        }

        [MenuItem("Tools/Facility/Capture Upgraded Graphics Preview (6 Rooms)", false, 111)]
        public static void CaptureUpgradedGraphicsPreview()
        {
            const string outputDir = "/Users/caodanh/.gemini/antigravity/brain/cc155396-9b60-4880-a38f-f7e01e5dde5f";
            Directory.CreateDirectory(outputDir);

            // Apply runtime visual pipeline temporarily in active scene for crisp WYSIWYG verification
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

            GameObject camObj = new GameObject("TempPreviewCaptureCamera");
            Camera cam = camObj.AddComponent<Camera>();
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.01f, 0.015f, 0.025f, 1f);
            var urpCam = camObj.AddComponent<UniversalAdditionalCameraData>();
            urpCam.renderPostProcessing = true;

            // Optional test flashlight rig to inspect procedural normal map relief on floor & wall tiles
            GameObject flashGo = new GameObject("TempPreviewFlashlight");
            Light2D flash = flashGo.AddComponent<Light2D>();
            flash.lightType = Light2D.LightType.Point;
            flash.color = new Color(1f, 0.95f, 0.82f, 1f);
            flash.intensity = 1.22f;
            flash.pointLightInnerRadius = 0.45f;
            flash.pointLightOuterRadius = 6.4f;
            flash.pointLightInnerAngle = 22f;
            flash.pointLightOuterAngle = 42f;
            flash.falloffIntensity = 0.62f;
            flash.volumetricEnabled = true;
            flash.volumeIntensity = 0.045f;
            flash.shadowsEnabled = true;
            flash.shadowIntensity = 0.8f;
            flash.volumetricShadowsEnabled = true;
            flash.shadowVolumeIntensity = 0.85f;
            {
                SerializedObject fso = new SerializedObject(flash);
                var q = fso.FindProperty("m_NormalMapQuality");
                var d = fso.FindProperty("m_NormalMapDistance");
                var u = fso.FindProperty("m_UseNormalMap");
                if (q != null) q.intValue = 0;
                if (d != null) d.floatValue = 0.85f;
                if (u != null) u.boolValue = true;
                fso.ApplyModifiedPropertiesWithoutUndo();
            }

            var shots = new (string file, Vector2 pos, float orthoSize, bool showFlashlight, float flashRot)[]
            {
                ("gfx_upgrade_medbay.png", new Vector2(-15.4f, 27.9f), 4.6f, true, -35f),
                ("gfx_upgrade_xenolab.png", new Vector2(-13.0f, -46.9f), 4.8f, false, 0f),
                ("gfx_upgrade_airlock.png", new Vector2(-0.5f, 13.0f), 4.8f, true, -110f),
                ("gfx_upgrade_messhall.png", new Vector2(-12.2f, -4.0f), 4.8f, true, -55f),
                ("gfx_upgrade_cargohold.png", new Vector2(-0.5f, -19.0f), 5.2f, true, -40f),
                ("gfx_upgrade_nodeb.png", new Vector2(-0.2f, -3.3f), 5.8f, true, -25f),
                ("diag_bedroom_after.png", new Vector2(-16.5f, 13.0f), 4.6f, false, 0f),
                ("audit_junction_nodea.png", new Vector2(0.0f, 28.0f), 5.2f, false, 0f),
                ("audit_crewquarters.png", new Vector2(0.0f, 42.9f), 5.6f, false, 0f),
                ("audit_consolealpha.png", new Vector2(15.4f, 27.8f), 4.8f, false, 0f),
                ("audit_powerrelay.png", new Vector2(12.5f, -46.4f), 5.4f, false, 0f),
                ("audit_reactorcore.png", new Vector2(13.0f, -64.0f), 6.0f, false, 0f),
                ("audit_ventshaft.png", new Vector2(14.5f, -4.5f), 5.2f, false, 0f),
            };

            const int width = 1280;
            const int height = 720;
            RenderTexture rt = new RenderTexture(width, height, 24, RenderTextureFormat.Default);
            cam.targetTexture = rt;

            try
            {
                // Ensure Light2D meshes & bounding spheres are built in EditMode after scene load
                MethodInfo mUpdateMesh = typeof(Light2D).GetMethod("UpdateMesh", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo mUpdateBounds = typeof(Light2D).GetMethod("UpdateBoundingSphere", BindingFlags.Instance | BindingFlags.NonPublic);
                Light2D[] sceneLights = UnityEngine.Object.FindObjectsByType<Light2D>(FindObjectsInactive.Include);
                for (int i = 0; i < sceneLights.Length; i++)
                {
                    if (sceneLights[i] == null) continue;
                    mUpdateMesh?.Invoke(sceneLights[i], new object[] { true });
                    mUpdateBounds?.Invoke(sceneLights[i], null);
                }

                // Pre-warm ambient particles so dust, spores, steam and sparks appear in preview captures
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
                    flashGo.SetActive(s.showFlashlight);
                    flashGo.transform.position = new Vector3(s.pos.x - 1.5f, s.pos.y + 0.8f, 0f);
                    flashGo.transform.rotation = Quaternion.Euler(0f, 0f, s.flashRot);
                    if (s.showFlashlight)
                    {
                        mUpdateMesh?.Invoke(flash, new object[] { true });
                        mUpdateBounds?.Invoke(flash, null);
                    }

                    VolumeManager.instance.Update(cam.transform, 1);
                    cam.Render();
                    RenderTexture.active = rt;
                    Texture2D tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    tex.Apply();
                    File.WriteAllBytes(Path.Combine(outputDir, s.file), tex.EncodeToPNG());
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
                UnityEngine.Object.DestroyImmediate(flashGo);
                if (director != null)
                {
                    UnityEngine.Object.DestroyImmediate(director.gameObject);
                }

                // Reload scene cleanly so runtime preview objects are never left in the authored scene
                string scenePath = SceneManager.GetActiveScene().path;
                if (!string.IsNullOrEmpty(scenePath))
                {
                    EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                }
            }

            Debug.Log($"[GraphicsVisualUpgradeTools] Captured 6 upgraded visual verification shots to '{outputDir}'.");
        }
    }
}
#endif
