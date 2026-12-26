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

        private const float RescanIntervalSeconds = 2.0f;

        private readonly List<ManagedLight> staticLights = new List<ManagedLight>(160);
        private float nextCullTime;
        private float nextRescanTime;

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
            nextRescanTime = Time.unscaledTime + RescanIntervalSeconds;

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

        /// <summary>
        /// Only lights attached to something whose Transform moves independently of the camera are
        /// exempt from viewport culling — everything else (flicker/pulse/terminal/state-driven fixtures)
        /// just animates color/intensity in place and is perfectly safe to disable off-screen, same as
        /// any other static light. Being off-screen already means invisible either way, so this list
        /// being short does not change what the player sees — it only widens how many lights the existing
        /// 0.15s viewport cull (see Update() below) actually gets to manage.
        /// </summary>
        private static bool IsDynamicOrScriptControlled(Light2D l)
        {
            string n = l.name;
            if (n.StartsWith("EmergencyStrobeLight2D_", System.StringComparison.Ordinal) ||
                n.StartsWith("HorrorStrobe_", System.StringComparison.Ordinal))
            {
                return true;
            }

            return l.GetComponentInParent<PlayerController>() != null ||
                   l.GetComponentInParent<DroneController>() != null ||
                   l.GetComponentInParent<DroneDockStation>() != null ||
                   l.GetComponentInParent<DroneStation>() != null ||
                   n == "Light_Console_Radar" ||
                   l.GetComponentInParent<ShadeVisualView>() != null;
        }

        /// <summary>
        /// Picks up lights that were off (and so skipped by RebuildSceneLights) at scene load or last
        /// rescan and have since been switched on by gameplay logic (task icons, door/junction/power
        /// lights as the facility powers up over a match) — otherwise they'd render uncontrolled,
        /// on-screen or not, for the rest of the match. Only ever adds: never re-evaluates or drops a
        /// light already in staticLights, so a light this component currently has disabled for being
        /// off-screen is never mistaken for "authored off" and permanently abandoned.
        /// </summary>
        private void DiscoverNewlyEnabledLights()
        {
            Light2D[] allLights = FindObjectsByType<Light2D>(FindObjectsInactive.Include);
            for (int i = 0; i < allLights.Length; i++)
            {
                Light2D l = allLights[i];
                if (l == null || !l.enabled || !l.gameObject.activeInHierarchy) continue;
                if (l.lightType == Light2D.LightType.Global) continue;
                if (IsDynamicOrScriptControlled(l)) continue;
                if (IsTracked(l)) continue;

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

        private bool IsTracked(Light2D l)
        {
            for (int i = 0; i < staticLights.Count; i++)
            {
                if (staticLights[i].Light == l) return true;
            }
            return false;
        }

        private void Update()
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer) return;

            float now = Time.unscaledTime;
            if (now >= nextRescanTime)
            {
                nextRescanTime = now + RescanIntervalSeconds;
                DiscoverNewlyEnabledLights();
            }

            if (staticLights.Count == 0) return;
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
