using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Environment.Interactables;
using TheLastSignal.Entities.Environment.VisualPass;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Entities.Player;
using TheLastSignal.Entities.Stations;
using TheLastSignal.Systems.Lighting;

namespace TheLastSignal.Juice
{
    /// <summary>
    /// Disables all Light2D components on DedicatedServer and viewport-culls static decorative
    /// Light2D components on Clients/Hosts every 0.15s so off-screen room lights cost 0 GPU time.
    /// </summary>
    public sealed class SceneLight2DCuller : MonoBehaviour
    {
        private struct ManagedLight
        {
            public Light2D Light;
            public Vector2 Position;
            public float Radius;
        }

        private static SceneLight2DCuller instance;
        private static UnityEngine.Camera cachedMainCamera;
        private static bool hooksRegistered;

        private readonly List<ManagedLight> staticLights = new List<ManagedLight>(160);
        private float nextCullTime;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void InitAfterSceneLoad()
        {
            if (!hooksRegistered)
            {
                hooksRegistered = true;
                SceneManager.sceneLoaded += HandleSceneLoaded;
            }
            EnsureInstanceAndRebuild();
        }

        private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            cachedMainCamera = null;
            EnsureInstanceAndRebuild();
        }

        private static void EnsureInstanceAndRebuild()
        {
            if (instance == null)
            {
                GameObject go = new GameObject("SceneLight2DCuller");
                DontDestroyOnLoad(go);
                instance = go.AddComponent<SceneLight2DCuller>();
            }
            instance.RebuildSceneLights();
        }

        public static void RefreshIfActive()
        {
            if (instance != null)
            {
                instance.RebuildSceneLights();
            }
        }

        public static UnityEngine.Camera GetMainCameraCached()
        {
            if (cachedMainCamera == null || !cachedMainCamera.isActiveAndEnabled)
            {
                cachedMainCamera = UnityEngine.Camera.main;
            }
            return cachedMainCamera;
        }

        public static bool IsNearMainCamera(Vector3 worldPos, float padding = 6.0f)
        {
            UnityEngine.Camera cam = GetMainCameraCached();
            if (cam == null) return true;

            Vector3 camPos = cam.transform.position;
            if (cam.orthographic)
            {
                float halfH = cam.orthographicSize + padding;
                float halfW = cam.orthographicSize * Mathf.Max(0.5f, cam.aspect) + padding;
                return Mathf.Abs(worldPos.x - camPos.x) <= halfW &&
                       Mathf.Abs(worldPos.y - camPos.y) <= halfH;
            }

            float maxDist = 22f + padding;
            float dx = worldPos.x - camPos.x;
            float dy = worldPos.y - camPos.y;
            return (dx * dx + dy * dy) <= maxDist * maxDist;
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        private void RebuildSceneLights()
        {
            staticLights.Clear();
            nextCullTime = 0f;

            Light2D[] allLights = FindObjectsByType<Light2D>(FindObjectsInactive.Include);
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                for (int i = 0; i < allLights.Length; i++)
                {
                    if (allLights[i] != null)
                    {
                        allLights[i].enabled = false;
                    }
                }
                return;
            }

            for (int i = 0; i < allLights.Length; i++)
            {
                Light2D l = allLights[i];
                if (l == null || !l.enabled || !l.gameObject.activeInHierarchy) continue;
                if (l.lightType == Light2D.LightType.Global) continue;
                if (IsDynamicOrScriptControlled(l)) continue;

                float radius = l.lightType == Light2D.LightType.Point
                    ? Mathf.Max(1.0f, l.pointLightOuterRadius)
                    : 6.0f;

                staticLights.Add(new ManagedLight
                {
                    Light = l,
                    Position = l.transform.position,
                    Radius = radius
                });
            }
        }

        private static bool IsDynamicOrScriptControlled(Light2D l)
        {
            return l.GetComponentInParent<PlayerController>() != null ||
                   l.GetComponentInParent<DroneController>() != null ||
                   l.GetComponentInParent<DroneDockStation>() != null ||
                   l.GetComponentInParent<DroneStation>() != null ||
                   l.name == "Light_Console_Radar" ||
                   l.GetComponentInParent<ShadeVisualView>() != null ||
                   l.GetComponentInParent<SafeLightJunction>() != null ||
                   l.GetComponentInParent<DoorIndicatorLight>() != null ||
                   l.GetComponentInParent<TaskLocation>() != null ||
                   l.GetComponentInParent<ReactorCoreVisualController>() != null ||
                   l.GetComponentInParent<FacilityPowerBrownout>() != null ||
                   l.GetComponent<GameplayLightSource>() != null ||
                   l.GetComponent<FlickeringLight>() != null ||
                   l.GetComponent<PulsingLight2D>() != null ||
                   l.GetComponent<VP_FlickerLight>() != null ||
                   l.GetComponent<VP_ConsoleProximityPulse>() != null ||
                   l.GetComponent<VP_SparkFX>() != null ||
                   l.GetComponent<VP_TerminalStateManager>() != null ||
                   l.GetComponentInParent<NodeBRedConduitChaser>() != null;
        }

        private void Update()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;
            if (staticLights.Count == 0) return;

            float now = Time.unscaledTime;
            if (now < nextCullTime) return;
            nextCullTime = now + 0.15f;

            UnityEngine.Camera cam = GetMainCameraCached();
            if (cam == null) return;

            Vector3 camPos = cam.transform.position;
            float baseHalfH = cam.orthographic ? cam.orthographicSize : 12f;
            float baseHalfW = baseHalfH * Mathf.Max(0.5f, cam.aspect);
            const float pad = 4.0f;

            for (int i = 0; i < staticLights.Count; i++)
            {
                ManagedLight entry = staticLights[i];
                if (entry.Light == null) continue;

                float marginX = baseHalfW + entry.Radius + pad;
                float marginY = baseHalfH + entry.Radius + pad;
                bool visible = Mathf.Abs(entry.Position.x - camPos.x) <= marginX &&
                               Mathf.Abs(entry.Position.y - camPos.y) <= marginY;

                if (entry.Light.enabled != visible)
                {
                    entry.Light.enabled = visible;
                }
            }
        }
    }
}
