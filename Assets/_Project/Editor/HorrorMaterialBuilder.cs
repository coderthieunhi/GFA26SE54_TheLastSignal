#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using TheLastSignal.Juice;
using TheLastSignal.Systems.Lighting;

namespace TheLastSignal.EditorTools
{
    public static class HorrorMaterialBuilder
    {
        private const string OverlayShaderName = "TheLastSignal/UI/HorrorSignalOverlay";
        private const string GroundFogShaderName = "TheLastSignal/2D/GroundFogHorror";
        private const string OverlayMatPath = "Assets/_Project/Resources/Materials/M_UI_HorrorSignalOverlay.mat";
        private const string GroundFogMatPath = "Assets/_Project/Resources/Materials/M_Horror_GroundFog.mat";

        [MenuItem("Tools/Facility/Generate Horror Materials", false, 120)]
        public static void CreateHorrorMaterials()
        {
            Directory.CreateDirectory("Assets/_Project/Resources/Materials");
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            CreateOrUpdateMaterial(OverlayMatPath, OverlayShaderName, mat =>
            {
                mat.SetColor("_Color", Color.white);
                mat.SetFloat("_GlitchIntensity", 0f);
                mat.SetFloat("_ScanlineIntensity", 0.03f);
                mat.SetFloat("_VeinIntensity", 0f);
                mat.SetFloat("_Pulse", 0f);
                mat.SetFloat("_BreathFog", 0f);
                mat.SetFloat("_SlashProgress", 0f);
                mat.SetFloat("_SlashAngle", -0.55f);
                mat.SetFloat("_UnscaledTime", 0f);
            });

            CreateOrUpdateMaterial(GroundFogMatPath, GroundFogShaderName, mat =>
            {
                mat.SetColor("_Color", new Color(0.55f, 0.78f, 0.88f, 0.85f));
                mat.SetVector("_Speed", new Vector4(0.04f, 0.015f, -0.025f, 0.02f));
                mat.SetFloat("_Scale", 3.2f);
                mat.SetFloat("_Softness", 0.85f);
            });

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[HorrorMaterialBuilder] Generated M_UI_HorrorSignalOverlay.mat and M_Horror_GroundFog.mat.");
        }

        private static void CreateOrUpdateMaterial(string assetPath, string shaderName, System.Action<Material> configure)
        {
            Shader shader = Shader.Find(shaderName);
            if (shader == null)
            {
                Debug.LogError($"[HorrorMaterialBuilder] Shader not found: '{shaderName}'");
                return;
            }

            if (ShaderUtil.ShaderHasError(shader))
            {
                Debug.LogError($"[HorrorMaterialBuilder] Shader '{shaderName}' has compilation errors!");
                return;
            }

            Material mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (mat == null)
            {
                mat = new Material(shader);
                configure?.Invoke(mat);
                AssetDatabase.CreateAsset(mat, assetPath);
            }
            else
            {
                mat.shader = shader;
                configure?.Invoke(mat);
                EditorUtility.SetDirty(mat);
            }
        }

        [MenuItem("Tools/Facility/Capture Horror Upgrade Preview", false, 121)]
        public static void CaptureHorrorUpgradePreview()
        {
            const string outputDir = "/Users/caodanh/.gemini/antigravity/brain/cc155396-9b60-4880-a38f-f7e01e5dde5f";
            Directory.CreateDirectory(outputDir);

            string scenePath = "Assets/Scenes/SampleScene_VisualPass_MedBay_v4_AutopsyTable.unity";
            if (File.Exists(scenePath))
            {
                EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            }

            AmbientDarknessPass.ApplyToCurrentScene();
            FacilityGraphicsDirector director = FacilityGraphicsDirector.GetOrCreate();
            director?.ApplyToCurrentScene();
            FacilityPropAnimator propAnim = Object.FindAnyObjectByType<FacilityPropAnimator>();
            propAnim?.PrewarmForPreview(1.75f);

            // Runtime-equivalent horror post-processing profile for accurate preview
            VolumeProfile tempProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            var vig = tempProfile.Add<Vignette>(true);
            vig.intensity.value = 0.28f;
            vig.smoothness.value = 0.44f;
            vig.color.value = new Color(0.02f, 0.02f, 0.04f, 1f);
            var ca = tempProfile.Add<ChromaticAberration>(true);
            ca.intensity.value = 0.14f;
            var grain = tempProfile.Add<FilmGrain>(true);
            grain.type.value = FilmGrainLookup.Medium1;
            grain.intensity.value = 0.16f;
            var colorAdj = tempProfile.Add<ColorAdjustments>(true);
            colorAdj.postExposure.value = 0.24f;
            colorAdj.contrast.value = 12f;
            colorAdj.saturation.value = -2f;
            var tone = tempProfile.Add<Tonemapping>(true);
            tone.mode.value = TonemappingMode.ACES;
            var bloom = tempProfile.Add<Bloom>(true);
            bloom.threshold.value = 0.90f;
            bloom.intensity.value = 0.36f;
            bloom.scatter.value = 0.62f;
            var split = tempProfile.Add<SplitToning>(true);
            split.shadows.value = new Color(0.36f, 0.46f, 0.54f, 1f);
            split.highlights.value = new Color(0.52f, 0.54f, 0.56f, 1f);
            split.balance.value = -10f;

            GameObject tempVolGo = new GameObject("TempHorrorPreviewVol");
            Volume tempVol = tempVolGo.AddComponent<Volume>();
            tempVol.isGlobal = true;
            tempVol.priority = 120f;
            tempVol.sharedProfile = tempProfile;

            GameObject camObj = new GameObject("TempHorrorPreviewCam");
            Camera cam = camObj.AddComponent<Camera>();
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.008f, 0.012f, 0.02f, 1f);
            var urpCam = camObj.AddComponent<UniversalAdditionalCameraData>();
            urpCam.renderPostProcessing = true;

            // Two-layer flashlight rig (Core + SpillHalo) to preview the upgraded beam
            GameObject flashGo = new GameObject("TempPreviewFlashlightCore");
            Light2D flashCore = flashGo.AddComponent<Light2D>();
            flashCore.lightType = Light2D.LightType.Point;
            flashCore.color = new Color(1f, 0.95f, 0.82f, 1f);
            flashCore.intensity = 1.22f;
            flashCore.pointLightInnerRadius = 0.45f;
            flashCore.pointLightOuterRadius = 6.4f;
            flashCore.pointLightInnerAngle = 22f;
            flashCore.pointLightOuterAngle = 42f;
            flashCore.falloffIntensity = 0.62f;
            flashCore.shadowsEnabled = true;
            flashCore.shadowIntensity = 0.8f;
            flashCore.volumetricEnabled = true;
            flashCore.volumeIntensity = 0.045f;

            GameObject spillGo = new GameObject("TempPreviewFlashlightSpill");
            spillGo.transform.SetParent(flashGo.transform, false);
            Light2D flashSpill = spillGo.AddComponent<Light2D>();
            flashSpill.lightType = Light2D.LightType.Point;
            flashSpill.color = flashCore.color;
            flashSpill.intensity = 0.39f;
            flashSpill.pointLightInnerRadius = 0.35f;
            flashSpill.pointLightOuterRadius = 3.58f;
            flashSpill.pointLightInnerAngle = 26f;
            flashSpill.pointLightOuterAngle = 86f;
            flashSpill.falloffIntensity = 0.72f;
            flashSpill.shadowsEnabled = true;
            flashSpill.shadowIntensity = 0.70f;

            // Optional rotating red emergency beacon for the stress preview frame
            GameObject beaconGo = new GameObject("TempPreviewRedBeacon");
            Light2D beacon = beaconGo.AddComponent<Light2D>();
            beacon.lightType = Light2D.LightType.Point;
            beacon.color = new Color(1.0f, 0.12f, 0.16f, 1f);
            beacon.intensity = 1.45f;
            beacon.pointLightInnerRadius = 0.8f;
            beacon.pointLightOuterRadius = 10.5f;
            beacon.pointLightInnerAngle = 22f;
            beacon.pointLightOuterAngle = 64f;
            beacon.falloffIntensity = 0.52f;
            beacon.shadowsEnabled = true;
            beacon.shadowIntensity = 0.86f;
            beacon.volumetricEnabled = true;
            beacon.volumeIntensity = 0.095f;
            beacon.enabled = false;

            // ScreenSpaceCamera canvas to capture the custom HorrorSignalOverlay shader in the rendered PNG
            Material overlayTemplate = Resources.Load<Material>("Materials/M_UI_HorrorSignalOverlay");
            Material overlayMat = overlayTemplate != null ? new Material(overlayTemplate) : null;
            GameObject canvasGo = new GameObject("TempHorrorOverlayCanvas", typeof(Canvas), typeof(CanvasScaler));
            Canvas overlayCanvas = canvasGo.GetComponent<Canvas>();
            overlayCanvas.renderMode = RenderMode.ScreenSpaceCamera;
            overlayCanvas.worldCamera = cam;
            overlayCanvas.planeDistance = 1f;
            overlayCanvas.sortingLayerName = "OverheadUI";
            overlayCanvas.sortingOrder = 500;
            GameObject imgGo = new GameObject("OverlayRawImage", typeof(RectTransform), typeof(RawImage));
            imgGo.transform.SetParent(canvasGo.transform, false);
            RectTransform rt = imgGo.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            RawImage overlayImg = imgGo.GetComponent<RawImage>();
            overlayImg.material = overlayMat;
            overlayImg.color = Color.white;
            overlayImg.enabled = false;

            var shots = new (string file, Vector2 pos, float orthoSize, bool showFlash, float flashRot, bool showHorrorOverlay, bool showBeacon)[]
            {
                ("horror_preview_medbay.png", new Vector2(-15.4f, 27.9f), 4.6f, true, -35f, false, false),
                ("horror_preview_xenolab.png", new Vector2(-13.0f, -46.9f), 4.8f, false, 0f, false, false),
                ("horror_preview_medbay_danger.png", new Vector2(-15.4f, 27.9f), 4.3f, true, -35f, true, true),
            };

            const int width = 1280;
            const int height = 720;
            RenderTexture rtTarget = new RenderTexture(width, height, 24, RenderTextureFormat.Default);
            cam.targetTexture = rtTarget;

            try
            {
                var mUpdateMesh = typeof(Light2D).GetMethod("UpdateMesh", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var mUpdateBounds = typeof(Light2D).GetMethod("UpdateBoundingSphere", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Light2D[] sceneLights = Object.FindObjectsByType<Light2D>(FindObjectsInactive.Include);
                for (int i = 0; i < sceneLights.Length; i++)
                {
                    if (sceneLights[i] == null) continue;
                    mUpdateMesh?.Invoke(sceneLights[i], new object[] { true });
                    mUpdateBounds?.Invoke(sceneLights[i], null);
                }

                ParticleSystem[] particles = Object.FindObjectsByType<ParticleSystem>(FindObjectsInactive.Exclude);
                for (int i = 0; i < particles.Length; i++)
                {
                    if (particles[i] != null) particles[i].Simulate(2.5f, true, true);
                }

                for (int i = 0; i < shots.Length; i++)
                {
                    var s = shots[i];
                    cam.orthographicSize = s.orthoSize;
                    cam.transform.position = new Vector3(s.pos.x, s.pos.y, -10f);

                    flashGo.SetActive(s.showFlash);
                    flashGo.transform.position = new Vector3(s.pos.x - 1.5f, s.pos.y + 0.8f, 0f);
                    flashGo.transform.rotation = Quaternion.Euler(0f, 0f, s.flashRot);
                    if (s.showFlash)
                    {
                        mUpdateMesh?.Invoke(flashCore, new object[] { true });
                        mUpdateBounds?.Invoke(flashCore, null);
                        mUpdateMesh?.Invoke(flashSpill, new object[] { true });
                        mUpdateBounds?.Invoke(flashSpill, null);
                    }

                    beacon.enabled = s.showBeacon;
                    if (s.showBeacon)
                    {
                        beaconGo.transform.position = new Vector3(s.pos.x + 2.2f, s.pos.y + 1.4f, 0f);
                        beaconGo.transform.rotation = Quaternion.Euler(0f, 0f, 130f);
                        mUpdateMesh?.Invoke(beacon, new object[] { true });
                        mUpdateBounds?.Invoke(beacon, null);
                    }

                    if (overlayMat != null && s.showHorrorOverlay)
                    {
                        overlayImg.enabled = true;
                        overlayMat.SetFloat("_UnscaledTime", 4.25f);
                        overlayMat.SetFloat("_GlitchIntensity", 0.58f);
                        overlayMat.SetFloat("_ScanlineIntensity", 0.06f);
                        overlayMat.SetFloat("_VeinIntensity", 0.78f);
                        overlayMat.SetFloat("_Pulse", 0.65f);
                        overlayMat.SetFloat("_BreathFog", 0.60f);
                        overlayMat.SetFloat("_SlashProgress", 0.72f);
                        overlayMat.SetFloat("_SlashAngle", -0.52f);
                        vig.color.value = new Color(0.24f, 0.01f, 0.03f, 1f);
                        vig.intensity.value = 0.42f;
                        colorAdj.saturation.value = -16f;
                        colorAdj.contrast.value = 18f;
                    }
                    else
                    {
                        overlayImg.enabled = false;
                        vig.color.value = new Color(0.02f, 0.02f, 0.04f, 1f);
                        vig.intensity.value = 0.26f;
                        colorAdj.saturation.value = -2f;
                        colorAdj.contrast.value = 12f;
                    }

                    VolumeManager.instance.Update(cam.transform, 1);
                    cam.Render();
                    RenderTexture.active = rtTarget;
                    Texture2D tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    tex.Apply();
                    File.WriteAllBytes(Path.Combine(outputDir, s.file), tex.EncodeToPNG());
                    Object.DestroyImmediate(tex);
                }
            }
            finally
            {
                cam.targetTexture = null;
                RenderTexture.active = null;
                Object.DestroyImmediate(rtTarget);
                Object.DestroyImmediate(canvasGo);
                if (overlayMat != null) Object.DestroyImmediate(overlayMat);
                Object.DestroyImmediate(beaconGo);
                Object.DestroyImmediate(flashGo);
                Object.DestroyImmediate(camObj);
                Object.DestroyImmediate(tempVolGo);
                Object.DestroyImmediate(tempProfile);
                if (director != null) Object.DestroyImmediate(director.gameObject);
                if (File.Exists(scenePath))
                {
                    EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                }
            }

            Debug.Log($"[HorrorMaterialBuilder] Captured 3 horror preview screenshots to '{outputDir}'.");
        }
    }
}
#endif
