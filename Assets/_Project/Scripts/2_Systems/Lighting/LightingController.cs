using System.Collections.Generic;
using UnityEngine;
using TheLastSignal.Systems;

namespace TheLastSignal.Systems.Lighting
{
    /// <summary>
    /// Host-authoritative source of truth for "is this point lit". Pure C# — never runs on clients
    /// (ARCHITECTURE_RULES.md Rule 1). Answers every gameplay light question from plain data and math
    /// (GameplayLightSource descriptors + one Physics2D.Linecast for cone occlusion), never from a
    /// Light2D — the headless server cannot render, so it must not depend on rendering components.
    ///
    /// Sources are discovered fresh every Tick (not push-registered) via FindObjectsByType, the same
    /// "look it up when needed" convention NetworkGameState/PlayerSpawner already use elsewhere in this
    /// project — this keeps it correct across RestartSession() and regardless of whether a given source
    /// (e.g. a player's flashlight cone) exists yet when Initialize() runs.
    /// </summary>
    public class LightingController : IGameSystem
    {
        /// <summary>Set while a session is active so other Host-side code (GameManager) can reach it
        /// without GameManager having to store its own reference. Mirrors GameManager.Instance's own
        /// static-singleton convention.</summary>
        public static LightingController Current { get; private set; }

        private struct TemporaryBlackoutZone
        {
            public Vector2 Center;
            public float RadiusSqr;
            public float ExpireTime;
        }

        private readonly LightingConfigSO config;
        private readonly int wallAndInteractableMask;
        private static int cachedInteractableMask;
        private static int cachedSceneWallMask;
        private static readonly List<TemporaryBlackoutZone> activeBlackouts = new List<TemporaryBlackoutZone>();

        public static void RegisterTemporaryBlackout(Vector2 center, float radius, float durationSeconds, float? currentTimeOverride = null)
        {
            if (radius <= 0f || durationSeconds <= 0f) return;
            float now = currentTimeOverride ?? Time.time;
            PruneExpiredBlackouts(now);
            activeBlackouts.Add(new TemporaryBlackoutZone
            {
                Center = center,
                RadiusSqr = radius * radius,
                ExpireTime = now + durationSeconds
            });
        }

        public static bool IsPointInTemporaryBlackout(Vector2 position, float? currentTimeOverride = null)
        {
            if (activeBlackouts.Count == 0) return false;
            float now = currentTimeOverride ?? Time.time;
            PruneExpiredBlackouts(now);
            for (int i = 0; i < activeBlackouts.Count; i++)
            {
                if ((activeBlackouts[i].Center - position).sqrMagnitude <= activeBlackouts[i].RadiusSqr)
                {
                    return true;
                }
            }
            return false;
        }

        public static void ClearTemporaryBlackouts()
        {
            activeBlackouts.Clear();
        }

        private static void PruneExpiredBlackouts(float now)
        {
            for (int i = activeBlackouts.Count - 1; i >= 0; i--)
            {
                if (activeBlackouts[i].ExpireTime <= now)
                {
                    activeBlackouts.RemoveAt(i);
                }
            }
        }

        private static bool IsSuppressedByBlackout(GameplayLightSource source, Vector2 queryPosition)
        {
            if (source == null || source.Type == GameplayLightType.Cone) return false;
            if (!IsPointInTemporaryBlackout(queryPosition)) return false;

            string name = source.gameObject.name;
            if (name.IndexOf("Airlock", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Bedroom", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("SafeLight", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }
            if (source.GetComponentInParent<TheLastSignal.Entities.Environment.Interactables.SafeLightJunction>() != null)
            {
                return false;
            }

            return true;
        }

        public ShadeLightExposure ShadeExposure { get; }

        public LightingController(LightingConfigSO config)
        {
            this.config = config;
            if (cachedInteractableMask == 0)
            {
                cachedInteractableMask = LayerMask.GetMask("Interactable");
            }
            wallAndInteractableMask = (config != null ? config.WallLayer : 0) | cachedInteractableMask;
            ShadeExposure = new ShadeLightExposure(config != null ? config.ShadeSpeedDebuffMultiplier : 0.7f);
        }

        /// <inheritdoc />
        public void Initialize()
        {
            Current = this;
        }

        /// <inheritdoc />
        public void Tick(float deltaTime)
        {
            // Sources are read directly from GameplayLightSource.ActiveSources with zero per-frame allocations.
        }

        /// <inheritdoc />
        public void Shutdown()
        {
            ClearTemporaryBlackouts();
            if (Current == this)
            {
                Current = null;
            }
        }

        /// <summary>True if any enabled source (zone, circle, or any cone) covers <paramref name="position"/>.</summary>
        public bool IsLit(Vector2 position)
        {
            return IsLitExcludingOwner(position, excludeOwnerId: null);
        }

        /// <summary>
        /// Same as <see cref="IsLit"/>, but ignores Cone sources owned by <paramref name="excludeOwnerId"/>.
        /// Used by SanitySystem so a Survivor's own flashlight doesn't count toward their own
        /// "in light" recovery bonus (the design calls for "another player's cone", not your own — your
        /// own flashlight only ever halves the darkness drain, see SanitySystem).
        /// </summary>
        public bool IsLitExcludingOwner(Vector2 position, string excludeOwnerId)
        {
            var sources = GameplayLightSource.ActiveSources;
            for (int i = 0; i < sources.Count; i++)
            {
                GameplayLightSource source = sources[i];
                if (source == null || !source.isActiveAndEnabled || !source.IsEnabled)
                {
                    continue;
                }

                if (source.Type == GameplayLightType.Cone && !string.IsNullOrEmpty(excludeOwnerId)
                    && source.OwnerId == excludeOwnerId)
                {
                    continue;
                }

                if (IsSuppressedByBlackout(source, position))
                {
                    continue;
                }

                if (Covers(source, position))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>True if <paramref name="position"/> is actively illuminated by a Drone's spotlight cone.</summary>
        public bool IsLitByDrone(Vector2 position)
        {
            var sources = GameplayLightSource.ActiveSources;
            for (int i = 0; i < sources.Count; i++)
            {
                GameplayLightSource source = sources[i];
                if (source == null || !source.isActiveAndEnabled || !source.IsEnabled)
                {
                    continue;
                }

                if (source.Type != GameplayLightType.Cone)
                {
                    continue;
                }

                if (source.gameObject.name.IndexOf("DroneCone", System.StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                if (IsSuppressedByBlackout(source, position))
                {
                    continue;
                }

                if (Covers(source, position))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Hook for the Shade epic: identical lighting test as IsLit, named for that call site's intent.
        /// No Shade-specific rule exists yet (e.g. a cone's own owner is never excluded here, since the
        /// Shade never owns a cone) — this is intentionally just IsLit under a clearer name.
        /// </summary>
        public bool IsExposedToLight(Vector2 shadePosition)
        {
            return IsLit(shadePosition);
        }

        private static readonly RaycastHit2D[] LinecastHits = new RaycastHit2D[4];

        /// <summary>
        /// Evaluates active scene GameplayLightSources directly without requiring a Host LightingController
        /// singleton, allowing remote Client peers (e.g. Client Player Shade) to mirror light exposure accurately.
        /// </summary>
        public static bool EvaluateSceneLightSources(Vector2 position)
        {
            if (cachedSceneWallMask == 0)
            {
                cachedSceneWallMask = LayerMask.GetMask("Obstacle", "Interactable");
            }
            var sceneSources = GameplayLightSource.ActiveSources;
            for (int i = 0; i < sceneSources.Count; i++)
            {
                GameplayLightSource source = sceneSources[i];
                if (source == null || !source.isActiveAndEnabled || !source.IsEnabled) continue;
                if (IsSuppressedByBlackout(source, position)) continue;

                if (CoversSource(source, position, cachedSceneWallMask))
                {
                    return true;
                }
            }
            return false;
        }

        private bool Covers(GameplayLightSource source, Vector2 position)
        {
            return CoversSource(source, position, wallAndInteractableMask);
        }

        private static bool CoversSource(GameplayLightSource source, Vector2 position, LayerMask wallLayer)
        {
            switch (source.Type)
            {
                case GameplayLightType.Zone:
                    return source.ZoneBounds != null && source.ZoneBounds.OverlapPoint(position);

                case GameplayLightType.Circle:
                    return (source.Position - position).sqrMagnitude <= source.CircleRadius * source.CircleRadius;

                case GameplayLightType.Cone:
                    if (!InCone(source, position)) return false;
                    if (wallLayer.value == 0) return true;
                    var filter = new ContactFilter2D
                    {
                        useTriggers = false,
                        useLayerMask = true,
                        layerMask = wallLayer
                    };
                    return Physics2D.Linecast(source.Position, position, filter, LinecastHits) == 0;

                default:
                    return false;
            }
        }

        private static bool InCone(GameplayLightSource source, Vector2 position)
        {
            Vector2 toPoint = position - source.Position;
            float distance = toPoint.magnitude;
            if (distance > source.ConeRange)
            {
                return false;
            }

            if (distance <= 0.0001f)
            {
                return true;
            }

            Vector2 aimDirection = AngleToDirection(source.AimAngleDegrees);
            float angleToPoint = Vector2.Angle(aimDirection, toPoint);
            return angleToPoint <= source.ConeAngleDegrees * 0.5f;
        }

        private bool OccludedByWall(Vector2 from, Vector2 to)
        {
            LayerMask wallLayer = config != null ? config.WallLayer : 0;
            if (wallLayer.value == 0)
            {
                return false;
            }

            // Single occlusion check per the design ("one Physics2D.Linecast against the wall layer" —
            // no per-pixel shadow simulation).
            return Physics2D.Linecast(from, to, wallLayer);
        }

        private static Vector2 AngleToDirection(float degrees)
        {
            float radians = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
        }
    }
}
