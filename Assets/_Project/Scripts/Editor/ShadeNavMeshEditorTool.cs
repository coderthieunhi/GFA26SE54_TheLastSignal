using Unity.AI.Navigation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using TheLastSignal.Systems.Monster;

namespace TheLastSignal.EditorTools
{
    /// <summary>
    /// Editor tooling to configure the dedicated "The Shade" NavMesh Agent Type (0.28m radius for
    /// 1.5m doorways) and bake the 2D-to-XZ NavMeshSurface for the active station scene.
    /// </summary>
    public static class ShadeNavMeshEditorTool
    {
        private const string ShadeAgentName = "The Shade";
        private const float ShadeRadius = 0.28f;
        private const float ShadeHeight = 1.5f;
        private const float ShadeClimb = 0.20f;
        private const float ShadeVoxelSize = 0.08f;

        [MenuItem("TheLastSignal/AI/Bake 2D Shade NavMesh")]
        public static void BakeActiveSceneMenu()
        {
            BakeInActiveScene();
        }

        public static NavMeshSurface BakeInActiveScene()
        {
            int shadeAgentId = EnsureShadeAgentSettings();

            ShadeNavMeshWorld world = Object.FindAnyObjectByType<ShadeNavMeshWorld>(FindObjectsInactive.Include);
            if (world == null)
            {
                GameObject go = new GameObject("Shade_NavMesh_2D");
                world = go.AddComponent<ShadeNavMeshWorld>();
            }

            world.EnsureSurfaceConfigured(shadeAgentId);
            world.RebuildProxyGeometry();

            NavMeshSurface surface = world.Surface;
            Scene activeScene = SceneManager.GetActiveScene();
            string assetPath = GetNavMeshAssetPath(activeScene, surface.gameObject.name);

            surface.RemoveData();
            surface.navMeshData = null;
            surface.BuildNavMesh();

            if (!string.IsNullOrEmpty(assetPath) && surface.navMeshData != null)
            {
                EnsureFolderForAsset(assetPath);
                NavMeshData existing = AssetDatabase.LoadAssetAtPath<NavMeshData>(assetPath);
                if (existing != null)
                {
                    NavMeshData builtTemp = surface.navMeshData;
                    EditorUtility.CopySerialized(builtTemp, existing);
                    existing.name = surface.gameObject.name;
                    surface.navMeshData = existing;
                    Object.DestroyImmediate(builtTemp);
                    EditorUtility.SetDirty(existing);
                }
                else
                {
                    AssetDatabase.CreateAsset(surface.navMeshData, assetPath);
                }

                surface.RemoveData();
                surface.AddData();
                EditorUtility.SetDirty(surface);
                AssetDatabase.SaveAssets();
            }

            if (activeScene.IsValid())
            {
                EditorSceneManager.MarkSceneDirty(activeScene);
            }

            var tri = NavMesh.CalculateTriangulation();
            Debug.Log($"[ShadeNavMeshEditorTool] Baked 2D Shade NavMesh for '{activeScene.name}' -> '{assetPath}': " +
                      $"agentId={shadeAgentId}, triangles={tri.indices.Length / 3}, vertices={tri.vertices.Length}.");

            return surface;
        }

        private static string GetNavMeshAssetPath(Scene scene, string surfaceName)
        {
            if (!scene.IsValid() || string.IsNullOrEmpty(scene.path))
            {
                return null;
            }

            string sceneDir = System.IO.Path.GetDirectoryName(scene.path)?.Replace('\\', '/');
            string folder = $"{sceneDir}/{scene.name}";
            return $"{folder}/NavMesh-{surfaceName}.asset";
        }

        private static void EnsureFolderForAsset(string assetPath)
        {
            string dir = System.IO.Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            if (string.IsNullOrEmpty(dir) || AssetDatabase.IsValidFolder(dir))
            {
                return;
            }

            string[] parts = dir.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = $"{current}/{parts[i]}";
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }
                current = next;
            }
        }

        public static int EnsureShadeAgentSettings()
        {
            Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/NavMeshAreas.asset");
            if (assets != null && assets.Length > 0 && assets[0] != null)
            {
                SerializedObject so = new SerializedObject(assets[0]);
                SerializedProperty settingsProp = so.FindProperty("m_Settings");
                SerializedProperty namesProp = so.FindProperty("m_SettingNames");

                if (settingsProp != null && namesProp != null && settingsProp.isArray && namesProp.isArray)
                {
                    int targetIdx = -1;
                    for (int i = 0; i < namesProp.arraySize; i++)
                    {
                        if (namesProp.GetArrayElementAtIndex(i).stringValue == ShadeAgentName)
                        {
                            targetIdx = i;
                            break;
                        }
                    }

                    // Reuse a single unnamed/extra slot (> 0) if present, else create one
                    if (targetIdx < 0 && settingsProp.arraySize > 1)
                    {
                        targetIdx = 1;
                    }

                    if (targetIdx < 0)
                    {
                        NavMesh.CreateSettings();
                        so.Update();
                        targetIdx = settingsProp.arraySize - 1;
                    }

                    if (targetIdx >= 0 && targetIdx < settingsProp.arraySize)
                    {
                        SerializedProperty entry = settingsProp.GetArrayElementAtIndex(targetIdx);
                        entry.FindPropertyRelative("agentRadius").floatValue = ShadeRadius;
                        entry.FindPropertyRelative("agentHeight").floatValue = ShadeHeight;
                        entry.FindPropertyRelative("agentSlope").floatValue = 45f;
                        entry.FindPropertyRelative("agentClimb").floatValue = ShadeClimb;
                        entry.FindPropertyRelative("minRegionArea").floatValue = 0.2f;
                        entry.FindPropertyRelative("manualCellSize").boolValue = true;
                        entry.FindPropertyRelative("cellSize").floatValue = ShadeVoxelSize;
                        entry.FindPropertyRelative("manualTileSize").boolValue = true;
                        entry.FindPropertyRelative("tileSize").intValue = 128;

                        if (targetIdx < namesProp.arraySize)
                        {
                            namesProp.GetArrayElementAtIndex(targetIdx).stringValue = ShadeAgentName;
                        }

                        int agentId = entry.FindPropertyRelative("agentTypeID").intValue;
                        so.ApplyModifiedPropertiesWithoutUndo();
                        AssetDatabase.SaveAssets();
                        return agentId;
                    }
                }
            }

            return 0;
        }
    }
}
