using System.Collections.Generic;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Tilemaps;
using TheLastSignal.Core;
using TheLastSignal.Entities;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Environment.Interactables;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Systems.Monster
{
    /// <summary>
    /// Bridges the 2D XY top-down station map to Unity's NavMeshSurface so NavMeshAgent steers cleanly
    /// around Tilemap walls, furniture, and props without disrupting 2D physics or sprite orientation.
    /// Doors stay walkable in the mesh so AI paths up to closed doors and breaches them naturally.
    /// </summary>
    [DisallowMultipleComponent]
    public class ShadeNavMeshWorld : MonoBehaviour
    {
        public static ShadeNavMeshWorld Current { get; private set; }

        [Header("NavMesh Configuration")]
        [SerializeField] private NavMeshSurface navMeshSurface;
        [SerializeField] private float defaultAgentRadius = 0.28f;
        [SerializeField] private float voxelSize = 0.08f;

        private const string WalkableRootName = "Proxy_Walkable";
        private const string ObstaclesRootName = "Proxy_Obstacles";

        // Key station landmarks validated across Bedroom, MedBay, Airlock, CargoHold, SubLevel, and Reactor
        private static readonly Vector2[] StationPatrolPoints =
        {
            new Vector2(0.0f, 13.0f),    // Central Airlock Hub
            new Vector2(0.0f, 29.5f),    // North Hallway / Node A Console
            new Vector2(-14.5f, 25.5f),  // MedBay Interior
            new Vector2(14.5f, 28.0f),   // Console Alpha Wing
            new Vector2(0.0f, 39.5f),    // Crew Quarters
            new Vector2(0.0f, -6.5f),    // Node B Junction
            new Vector2(-10.5f, -4.0f),  // Mess Hall
            new Vector2(10.0f, -4.0f),   // Vent Shaft / East Lab
            new Vector2(0.0f, -18.5f),   // Cargo Hold
            new Vector2(0.0f, -34.5f),   // Node C Safe-Light Junction
            new Vector2(-12.5f, -46.0f), // Deep Storage
            new Vector2(13.0f, -48.5f),  // Power Relay Bay
            new Vector2(13.0f, -61.5f)   // Reactor Core Entrance
        };

        private static readonly Vector2[] EvacuationInterceptPoints =
        {
            new Vector2(13.0f, -55.0f),  // Reactor Exit Corridor
            new Vector2(0.0f, -34.5f),   // Node C Junction
            new Vector2(0.0f, -18.5f),   // Cargo Hold
            new Vector2(0.0f, -6.5f),    // Node B Hub
            new Vector2(0.0f, 13.0f),    // Airlock Checkpoint
            new Vector2(-9.5f, 13.0f)    // Bedroom Corridor Approach
        };

        public NavMeshSurface Surface => navMeshSurface;

        private void Awake()
        {
            Current = this;
            if (navMeshSurface == null)
            {
                navMeshSurface = GetComponent<NavMeshSurface>();
            }

            // Ensure baked data is registered at runtime, or bake in-memory fallback if scene wasn't pre-baked
            if (navMeshSurface != null)
            {
                if (navMeshSurface.navMeshData == null)
                {
                    RebuildProxyAndBakeRuntime();
                }
                else
                {
                    navMeshSurface.RemoveData();
                    navMeshSurface.AddData();
                }
            }
        }

        private void OnDestroy()
        {
            if (Current == this)
            {
                Current = null;
            }
        }

        public static IReadOnlyList<Vector2> GetPatrolWaypoints(bool evacuationMode)
        {
            return evacuationMode ? EvacuationInterceptPoints : StationPatrolPoints;
        }

        public static bool TrySample2D(Vector2 position2D, float maxDistance, out Vector2 sampled2D, int areaMask = NavMesh.AllAreas)
        {
            Vector3 query = new Vector3(position2D.x, position2D.y, 0f);
            if (NavMesh.SamplePosition(query, out NavMeshHit hit, maxDistance, areaMask))
            {
                sampled2D = new Vector2(hit.position.x, hit.position.y);
                return true;
            }

            sampled2D = position2D;
            return false;
        }

        /// <summary>
        /// Ensures a runtime ShadeNavMeshWorld exists in the current scene (fallback when playing a scene
        /// that hasn't had Bake 2D Shade NavMesh saved into it yet).
        /// </summary>
        public static ShadeNavMeshWorld EnsureInSceneRuntime()
        {
            if (Current != null)
            {
                return Current;
            }

            ShadeNavMeshWorld existing = FindAnyObjectByType<ShadeNavMeshWorld>(FindObjectsInactive.Include);
            if (existing != null)
            {
                Current = existing;
                return existing;
            }

            GameObject go = new GameObject("Shade_NavMesh_2D");
            go.transform.position = Vector3.zero;
            go.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);
            ShadeNavMeshWorld world = go.AddComponent<ShadeNavMeshWorld>();
            return world;
        }

        public void RebuildProxyAndBakeRuntime()
        {
            EnsureSurfaceConfigured(ResolveOrCreateShadeAgentTypeId());
            RebuildProxyGeometry();
            navMeshSurface.BuildNavMesh();
        }

        public void EnsureSurfaceConfigured(int agentTypeId)
        {
            transform.position = Vector3.zero;
            transform.rotation = Quaternion.Euler(-90f, 0f, 0f);
            transform.localScale = Vector3.one;

            if (navMeshSurface == null)
            {
                navMeshSurface = GetComponent<NavMeshSurface>();
                if (navMeshSurface == null)
                {
                    navMeshSurface = gameObject.AddComponent<NavMeshSurface>();
                }
            }

            navMeshSurface.agentTypeID = agentTypeId;
            navMeshSurface.collectObjects = CollectObjects.Children;
            navMeshSurface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
            navMeshSurface.defaultArea = 0; // Walkable
            navMeshSurface.ignoreNavMeshAgent = true;
            navMeshSurface.ignoreNavMeshObstacle = true;
            navMeshSurface.overrideVoxelSize = true;
            navMeshSurface.voxelSize = Mathf.Clamp(voxelSize, 0.05f, 0.25f);
            navMeshSurface.overrideTileSize = true;
            navMeshSurface.tileSize = 128;
            navMeshSurface.minRegionArea = 0.2f;
        }

        public int ResolveOrCreateShadeAgentTypeId()
        {
            int count = NavMesh.GetSettingsCount();
            for (int i = 0; i < count; i++)
            {
                NavMeshBuildSettings s = NavMesh.GetSettingsByIndex(i);
                if (Mathf.Abs(s.agentRadius - defaultAgentRadius) < 0.03f)
                {
                    return s.agentTypeID;
                }
            }

            NavMeshBuildSettings shadeSettings = NavMesh.CreateSettings();
            shadeSettings.agentRadius = defaultAgentRadius;
            shadeSettings.agentHeight = 1.5f;
            shadeSettings.agentSlope = 45f;
            shadeSettings.agentClimb = 0.2f;
            return shadeSettings.agentTypeID;
        }

        public void RebuildProxyGeometry()
        {
            ClearChild(WalkableRootName);
            ClearChild(ObstaclesRootName);

            int ignoreRaycastLayer = LayerMask.NameToLayer("Ignore Raycast");
            if (ignoreRaycastLayer < 0) ignoreRaycastLayer = 2;

            GameObject walkRoot = new GameObject(WalkableRootName);
            walkRoot.layer = ignoreRaycastLayer;
            walkRoot.transform.SetParent(transform, false);

            GameObject obsRoot = new GameObject(ObstaclesRootName);
            obsRoot.layer = ignoreRaycastLayer;
            obsRoot.transform.SetParent(transform, false);
            NavMeshModifier obsModifier = obsRoot.AddComponent<NavMeshModifier>();
            obsModifier.overrideArea = true;
            obsModifier.area = 1; // Not Walkable
            obsModifier.ignoreFromBuild = false;

            BuildTilemapProxies(walkRoot.transform, obsRoot.transform, ignoreRaycastLayer);
            BuildCollider2DObstacleProxies(obsRoot.transform, ignoreRaycastLayer);
        }

        private void BuildTilemapProxies(Transform walkRoot, Transform obsRoot, int layer)
        {
            Tilemap[] tilemaps = FindObjectsByType<Tilemap>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            for (int i = 0; i < tilemaps.Length; i++)
            {
                Tilemap tm = tilemaps[i];
                if (tm == null) continue;

                bool hasSolidTilemapCollider = tm.GetComponent<TilemapCollider2D>() != null;
                bool isFloor = !hasSolidTilemapCollider && tm.name.IndexOf("Floor", System.StringComparison.OrdinalIgnoreCase) >= 0;
                if (!hasSolidTilemapCollider && !isFloor) continue;

                tm.CompressBounds();
                BoundsInt bounds = tm.cellBounds;
                Vector3 cellSize = tm.layoutGrid != null ? tm.layoutGrid.cellSize : Vector3.one;

                if (isFloor)
                {
                    EmitMergedTilemapStrips(tm, bounds, cellSize, walkRoot, layer, isObstacle: false);
                }
                else
                {
                    EmitMergedTilemapStrips(tm, bounds, cellSize, obsRoot, layer, isObstacle: true);
                }
            }
        }

        private void EmitMergedTilemapStrips(
            Tilemap tm,
            BoundsInt bounds,
            Vector3 cellSize,
            Transform parent,
            int layer,
            bool isObstacle)
        {
            int stripCount = 0;
            for (int y = bounds.yMin; y < bounds.yMax; y++)
            {
                int runStartX = int.MinValue;
                for (int x = bounds.xMin; x <= bounds.xMax; x++)
                {
                    bool filled = false;
                    if (x < bounds.xMax)
                    {
                        Vector3Int cell = new Vector3Int(x, y, 0);
                        if (tm.HasTile(cell))
                        {
                            filled = !isObstacle || tm.GetColliderType(cell) != Tile.ColliderType.None;
                        }
                    }

                    if (filled)
                    {
                        if (runStartX == int.MinValue) runStartX = x;
                    }
                    else if (runStartX != int.MinValue)
                    {
                        int runLen = x - runStartX;
                        Vector3 worldStart = tm.CellToWorld(new Vector3Int(runStartX, y, 0));
                        float width = runLen * cellSize.x;
                        float height = cellSize.y;
                        Vector2 worldCenter = new Vector2(worldStart.x + width * 0.5f, worldStart.y + height * 0.5f);

                        CreateLocalAlignedBox(
                            parent,
                            $"{tm.name}_Strip_{stripCount++}",
                            worldCenter,
                            Quaternion.identity,
                            new Vector2(width, height),
                            layer,
                            isObstacle);

                        runStartX = int.MinValue;
                    }
                }
            }
        }

        private void BuildCollider2DObstacleProxies(Transform obsRoot, int layer)
        {
            int obstacleLayer = LayerMask.NameToLayer("Obstacle");
            int defaultLayer = LayerMask.NameToLayer("Default");
            int interactableLayer = LayerMask.NameToLayer("Interactable");

            Collider2D[] colliders = FindObjectsByType<Collider2D>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            int proxyIdx = 0;

            for (int i = 0; i < colliders.Length; i++)
            {
                Collider2D col = colliders[i];
                if (col == null || col.isTrigger) continue;
                if (col is TilemapCollider2D || col is CompositeCollider2D) continue;

                int goLayer = col.gameObject.layer;
                if (goLayer != obstacleLayer && goLayer != defaultLayer && goLayer != interactableLayer)
                {
                    continue;
                }

                // Doors stay walkable in NavMesh so AI routes up to closed doors and pries them open;
                // dynamic entities / zones never bake into static NavMesh obstacles.
                if (col.GetComponentInParent<DoorController>() != null ||
                    col.GetComponentInParent<Door>() != null ||
                    col.GetComponentInParent<PlayerController>() != null ||
                    col.GetComponentInParent<PlayerHealth>() != null ||
                    col.GetComponentInParent<TheLastSignal.Entities.Monster.ShadeAIController>() != null ||
                    col.GetComponentInParent<ExitZone>() != null ||
                    col.GetComponentInParent<HazardZone>() != null ||
                    col.GetComponentInParent<SafeLightJunction>() != null)
                {
                    continue;
                }

                if (col is BoxCollider2D box)
                {
                    Vector3 worldCenter = box.transform.TransformPoint(box.offset);
                    Vector3 lossy = box.transform.lossyScale;
                    Vector2 worldSize = new Vector2(Mathf.Abs(box.size.x * lossy.x), Mathf.Abs(box.size.y * lossy.y));
                    if (worldSize.x < 0.05f || worldSize.y < 0.05f) continue;

                    CreateLocalAlignedBox(
                        obsRoot,
                        $"ObsBox_{col.name}_{proxyIdx++}",
                        worldCenter,
                        box.transform.rotation,
                        worldSize,
                        layer,
                        isObstacle: true);
                }
                else if (col is CircleCollider2D circle)
                {
                    Vector3 worldCenter = circle.transform.TransformPoint(circle.offset);
                    Vector3 lossy = circle.transform.lossyScale;
                    float diameter = circle.radius * 2f * Mathf.Max(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y));
                    if (diameter < 0.05f) continue;

                    CreateLocalAlignedBox(
                        obsRoot,
                        $"ObsCircle_{col.name}_{proxyIdx++}",
                        worldCenter,
                        Quaternion.identity,
                        new Vector2(diameter, diameter),
                        layer,
                        isObstacle: true);
                }
                else if (col is CapsuleCollider2D capsule)
                {
                    Vector3 worldCenter = capsule.transform.TransformPoint(capsule.offset);
                    Vector3 lossy = capsule.transform.lossyScale;
                    Vector2 worldSize = new Vector2(Mathf.Abs(capsule.size.x * lossy.x), Mathf.Abs(capsule.size.y * lossy.y));
                    if (worldSize.x < 0.05f || worldSize.y < 0.05f) continue;

                    CreateLocalAlignedBox(
                        obsRoot,
                        $"ObsCapsule_{col.name}_{proxyIdx++}",
                        worldCenter,
                        capsule.transform.rotation,
                        worldSize,
                        layer,
                        isObstacle: true);
                }
            }
        }

        private void CreateLocalAlignedBox(
            Transform parent,
            string name,
            Vector2 worldCenter2D,
            Quaternion worldRot2D,
            Vector2 worldSize2D,
            int layer,
            bool isObstacle)
        {
            GameObject go = new GameObject(name);
            go.layer = layer;
            go.transform.SetParent(parent, false);

            Vector3 rootLocal = transform.InverseTransformPoint(new Vector3(worldCenter2D.x, worldCenter2D.y, 0f));
            go.transform.localPosition = rootLocal + new Vector3(0f, isObstacle ? 0.5f : -0.05f, 0f);
            go.transform.localRotation = Quaternion.Inverse(transform.rotation) * worldRot2D * transform.rotation;

            BoxCollider box = go.AddComponent<BoxCollider>();
            box.center = Vector3.zero;
            box.size = new Vector3(worldSize2D.x, isObstacle ? 1.0f : 0.1f, worldSize2D.y);
        }

        private void ClearChild(string childName)
        {
            Transform existing = transform.Find(childName);
            if (existing == null) return;

            if (Application.isPlaying)
            {
                Destroy(existing.gameObject);
            }
            else
            {
                DestroyImmediate(existing.gameObject);
            }
        }
    }
}
