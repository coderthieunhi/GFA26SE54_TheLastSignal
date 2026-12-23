using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;
using TheLastSignal.Core;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Environment.Interactables;
using TheLastSignal.Entities.Player;
using TheLastSignal.Systems.Lighting;
using TheLastSignal.Systems.Monster;
using TheLastSignal.UI;

namespace TheLastSignal.Entities.Monster
{
    /// <summary>
    /// Solo-mode NavMesh-driven AI controller for The Shade.
    /// Uses Unity's NavMeshAgent (on the 2D-to-XZ ShadeNavMeshWorld) to patrol the station,
    /// investigate player presence, breach closed doors, and execute telegraphed Claw Slash &
    /// Shadow Dash abilities tuned for fair ~50/50 solo play.
    /// </summary>
    [RequireComponent(typeof(Rigidbody2D))]
    [RequireComponent(typeof(CapsuleCollider2D))]
    [RequireComponent(typeof(SpriteRenderer))]
    [RequireComponent(typeof(NavMeshAgent))]
    [RequireComponent(typeof(ShadeVisualView))]
    [RequireComponent(typeof(ShadeStunState))]
    public class ShadeAIController : MonoBehaviour
    {
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        [Header("Movement & Balance (50/50 Solo Tuning)")]
        [SerializeField] private float lurkSpeed = 1.85f;
        [SerializeField] private float stalkSpeed = 2.85f;
        [SerializeField] private float lightDebuffMultiplier = 0.64f;
        [SerializeField] private float safeZoneDebuffMultiplier = 0.50f;
        [SerializeField] private float acceleration = 18f;

        [Header("Perception")]
        [SerializeField] private float sightRange = 8.5f;
        [SerializeField] private float hearingMovingRange = 3.4f;
        [SerializeField] private float hearingIdleRange = 1.4f;
        [SerializeField] private float safeZoneRepelTriggerSeconds = 0.35f;
        [SerializeField] private float safeZoneRepelDuration = 3.0f;

        [Header("Claw Slash (3 Hits to Down)")]
        [SerializeField] private float slashDamage = 20f;
        [SerializeField] private float slashTriggerRange = 1.65f;
        [SerializeField] private float slashHitRadius = 1.15f;
        [SerializeField] private float slashCooldown = 4.95f;
        [SerializeField] private float slashWindupDuration = 0.25f;
        [SerializeField] private float slashRecoveryDuration = 0.90f;

        [Header("Shadow Dash")]
        [SerializeField] private float dashMinRange = 3.2f;
        [SerializeField] private float dashMaxRange = 5.4f;
        [SerializeField] private float dashDistance = 4.2f;
        [SerializeField] private float dashDuration = 0.18f;
        [SerializeField] private float dashCooldown = 25.5f;
        [SerializeField] private float dashWindupDuration = 0.30f;
        [SerializeField] private float dashLandingPause = 0.45f;

        [Header("Door Breach")]
        [SerializeField] private float doorCheckDistance = 0.85f;
        [SerializeField] private float doorBreachDuration = 1.25f;

        [Header("Config")]
        [SerializeField] private MonsterConfigSO monsterConfig;

        private Rigidbody2D rb;
        private NavMeshAgent agent;
        private ShadeVisualView visualView;
        private ShadeStunState stunState;
        private MonsterFSM fsm;

        private LayerMask obstacleAndDoorMask;
        private LayerMask interactableMask;
        private LayerMask dashBlockingMask;

        private Vector2 facingDir = Vector2.down;
        private Vector2 desiredVelocity2D;
        private Vector2 currentVelocity2D;

        private float slashTimer;
        private float dashTimer = 2.0f; // Small opening grace before first dash
        private float repathTimer;
        private float patrolWaitTimer;
        private bool isWaitingAtPatrol;
        private float safeZoneExposureTimer;
        private float repelTimer;
        private Vector2 repelFromPoint;

        private float stuckCheckTimer;
        private Vector2 lastStuckSamplePos;
        private float airlockAvoidCooldown;
        private float safeZoneAvoidCooldown;
        private Vector2 forcedTacticGoal;
        private float forcedTacticTimer;
        private int tacticRotateCursor;
        private StationRepair[] cachedStations;
        private float lastTacticAlertTime = -10f;

        private int patrolIndex;
        private int cachedSampledPatrolIndex = -1;
        private bool cachedSampledEvacMode;
        private Vector2 cachedSampledPatrolGoal;
        private float nextDoorAheadCheckTime;
        private PlayerHealth cachedTargetHealthForCtrl;
        private PlayerController cachedTargetCtrl;
        private MonsterState previousState = MonsterState.Lurk;
        private bool wasEvacuation;
        private bool isDashing;
        private bool isPerformingAction;
        private Coroutine actionCoroutine;

        private static readonly List<ShadeAIController> activeInstances = new List<ShadeAIController>();
        public static IReadOnlyList<ShadeAIController> ActiveInstances => activeInstances;

        private readonly RaycastHit2D[] rayBuffer = new RaycastHit2D[12];
        private float externalSpeedMultiplier = 1f;

        public MonsterState CurrentState => fsm != null ? fsm.CurrentState : MonsterState.Lurk;
        public bool IsStunned => stunState != null && stunState.IsStunned;

        public void SetExternalSpeedMultiplier(float multiplier)
        {
            externalSpeedMultiplier = Mathf.Clamp(multiplier, 0.25f, 2f);
        }

        private bool TryFilterNoisePosition(Vector2 rawOrigin, out Vector2 filteredOrigin)
        {
            if (ShadeNavMeshWorld.IsPositionInAirlock(rawOrigin, 0.25f))
            {
                if (airlockAvoidCooldown > 0f)
                {
                    filteredOrigin = rawOrigin;
                    return false;
                }
                filteredOrigin = ShadeNavMeshWorld.ClampOutsideAirlock(rawOrigin, transform.position, 0.70f);
                return true;
            }
            filteredOrigin = rawOrigin;
            return true;
        }

        /// <summary>Alerts active offline Shade AI to loud world noise within radius.</summary>
        public static void NotifyNoise(Vector2 noiseOrigin, float alertRadius)
        {
            ShadeAIController ai = FindAnyObjectByType<ShadeAIController>();
            if (ai == null || ai.fsm == null || ai.IsStunned || ai.ShouldPauseAI()) return;
            if (ai.repelTimer > 0f || ai.isPerformingAction || ai.fsm.CurrentState == MonsterState.Attack) return;
            if (!ai.TryFilterNoisePosition(noiseOrigin, out Vector2 filteredOrigin)) return;

            float radiusSqr = alertRadius * alertRadius;
            if (((Vector2)ai.transform.position - filteredOrigin).sqrMagnitude <= radiusSqr)
            {
                ai.fsm.SetLastKnownTarget(filteredOrigin, 6.0f);
                ai.repathTimer = 0f;
            }
        }

        public void Initialize(MonsterConfigSO config, Vector2 spawnPosition)
        {
            if (config != null)
            {
                monsterConfig = config;
            }

            fsm = new MonsterFSM(monsterConfig);
            fsm.Initialize();
            previousState = fsm.CurrentState;

            transform.position = new Vector3(spawnPosition.x, spawnPosition.y, 0f);
            if (rb != null)
            {
                rb.position = spawnPosition;
                rb.linearVelocity = Vector2.zero;
            }

            EnsureNavMeshAgentConfigured();
            SnapAgentTo2DPosition(spawnPosition);
            lastStuckSamplePos = spawnPosition;
            patrolIndex = PickStartingPatrolIndex(spawnPosition);
        }

        public void ApplySoloDifficulty(SoloDifficulty difficulty)
        {
            var cfg = TheLastSignal.Core.Backend.GameBalanceRuntime.Active;
            if (cfg != null)
            {
                lurkSpeed = cfg.shadeAiLurkSpeed;
                stalkSpeed = cfg.shadeAiStalkSpeed;
                lightDebuffMultiplier = cfg.shadeAiLightSlowMultiplier;
                safeZoneDebuffMultiplier = cfg.shadeAiSafeZoneSlowMultiplier;
                safeZoneRepelDuration = cfg.shadeAiSafeZoneRepelDurationSec;
                sightRange = cfg.shadeAiSightRange;
                hearingMovingRange = cfg.shadeAiHearingMovingRange;
                slashDamage = cfg.shadeAiSlashDamage;
                slashCooldown = cfg.shadeAiSlashCooldownSec;
                dashCooldown = cfg.shadeAiDashCooldownSec;
                dashDistance = cfg.shadeAiDashDistance;
                doorBreachDuration = cfg.shadeAiDoorBreachDurationSec;
            }

            switch (difficulty)
            {
                case SoloDifficulty.Easy:
                    lurkSpeed *= 0.85f;
                    stalkSpeed *= 0.86f;
                    sightRange *= 0.85f;
                    slashDamage = Mathf.Max(15f, slashDamage * 0.76f);
                    slashCooldown *= 1.35f;
                    dashCooldown *= 1.30f;
                    break;
                case SoloDifficulty.Hard:
                    lurkSpeed *= 1.12f;
                    stalkSpeed *= 1.12f;
                    sightRange *= 1.15f;
                    slashDamage = Mathf.Max(25f, slashDamage * 1.12f);
                    slashCooldown *= 0.80f;
                    dashCooldown *= 0.78f;
                    break;
                case SoloDifficulty.Normal:
                default:
                    break;
            }
        }

        private void OnEnable()
        {
            if (!activeInstances.Contains(this))
            {
                activeInstances.Add(this);
            }
        }

        private void OnDisable()
        {
            activeInstances.Remove(this);
        }

        private void OnDestroy()
        {
            activeInstances.Remove(this);
        }

        private void Awake()
        {
            // AI Shade never runs during multiplayer PvP sessions
            if (IsNetworkSessionActive)
            {
                Destroy(gameObject);
                return;
            }

            if (!CompareTag("Monster"))
            {
                tag = "Monster";
            }

            rb = GetComponent<Rigidbody2D>();
            rb.gravityScale = 0f;
            rb.mass = 1000f;
            rb.linearDamping = 10f;
            rb.constraints = RigidbodyConstraints2D.FreezeRotation;
            rb.interpolation = RigidbodyInterpolation2D.Interpolate;

            CapsuleCollider2D col = GetComponent<CapsuleCollider2D>();
            col.size = new Vector2(0.54f, 0.54f);
            col.offset = Vector2.zero;

            SpriteRenderer sr = GetComponent<SpriteRenderer>();
            cachedBodyRenderer = sr;
            sr.sortingLayerName = "Characters";
            lastDepthSortOrder = Mathf.RoundToInt(-(transform.position.y - 0.45f) * 100f);
            sr.sortingOrder = lastDepthSortOrder;
            ApplyCharacterLitMaterial(sr);

            visualView = GetComponent<ShadeVisualView>();
            stunState = GetComponent<ShadeStunState>();
            agent = GetComponent<NavMeshAgent>();

            obstacleAndDoorMask = LayerMask.GetMask("Obstacle", "Interactable", "Default");
            interactableMask = LayerMask.GetMask("Interactable");
            dashBlockingMask = LayerMask.GetMask("Obstacle", "Default", "Interactable");

            ShadeNavMeshWorld.EnsureInSceneRuntime();
            EnsureNavMeshAgentConfigured();

            if (fsm == null)
            {
                fsm = new MonsterFSM(monsterConfig);
                fsm.Initialize();
                previousState = fsm.CurrentState;
            }

            visualView.SetAiState(facingDir, false, false);
        }

        private SpriteRenderer cachedBodyRenderer;
        private int lastDepthSortOrder = int.MinValue;

        private static void ApplyCharacterLitMaterial(SpriteRenderer targetRenderer)
        {
            if (targetRenderer == null) return;
            Material pixelSmoothMat = Resources.Load<Material>("Materials/M_Sprite_Lit_PixelSmooth_Runtime");
            if (pixelSmoothMat != null)
            {
                targetRenderer.sharedMaterial = pixelSmoothMat;
                return;
            }
            PlayerController anyPlayer = FindAnyObjectByType<PlayerController>(FindObjectsInactive.Include);
            SpriteRenderer playerSr = anyPlayer != null ? anyPlayer.GetComponentInChildren<SpriteRenderer>() : null;
            if (playerSr != null && playerSr.sharedMaterial != null)
            {
                targetRenderer.sharedMaterial = playerSr.sharedMaterial;
            }
        }

        private void LateUpdate()
        {
            if (TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer) return;
            if (cachedBodyRenderer == null)
            {
                cachedBodyRenderer = GetComponent<SpriteRenderer>();
                if (cachedBodyRenderer == null) return;
            }
            int nextOrder = Mathf.RoundToInt(-(transform.position.y - 0.45f) * 100f);
            if (nextOrder != lastDepthSortOrder)
            {
                lastDepthSortOrder = nextOrder;
                cachedBodyRenderer.sortingOrder = nextOrder;
            }
        }

        private void EnsureNavMeshAgentConfigured()
        {
            if (agent == null) return;

            ShadeNavMeshWorld world = ShadeNavMeshWorld.Current ?? ShadeNavMeshWorld.EnsureInSceneRuntime();
            if (world != null && world.Surface != null)
            {
                agent.agentTypeID = world.Surface.agentTypeID;
            }

            agent.updatePosition = false;
            agent.updateRotation = false;
            agent.updateUpAxis = false;
            agent.radius = 0.28f;
            agent.height = 1.5f;
            agent.acceleration = 24f;
            agent.angularSpeed = 0f;
            agent.stoppingDistance = 0.25f;
            agent.autoBraking = true;
            agent.obstacleAvoidanceType = ObstacleAvoidanceType.LowQualityObstacleAvoidance;
        }

        private void SnapAgentTo2DPosition(Vector2 pos2D)
        {
            if (agent == null || !agent.enabled) return;

            if (ShadeNavMeshWorld.TrySample2D(pos2D, 3.0f, out Vector2 sampled, agent.areaMask))
            {
                agent.Warp(new Vector3(sampled.x, sampled.y, 0f));
            }
            else
            {
                agent.Warp(new Vector3(pos2D.x, pos2D.y, 0f));
            }
        }

        private void Update()
        {
            if (IsNetworkSessionActive)
            {
                Destroy(gameObject);
                return;
            }

            if (ShouldPauseAI())
            {
                HaltMotion();
                visualView?.SetLightExposureVisual(false, false);
                visualView?.SetAiState(facingDir, false, false);
                return;
            }

            if (slashTimer > 0f) slashTimer = Mathf.Max(0f, slashTimer - Time.deltaTime);
            if (dashTimer > 0f) dashTimer = Mathf.Max(0f, dashTimer - Time.deltaTime);
            if (repathTimer > 0f) repathTimer = Mathf.Max(0f, repathTimer - Time.deltaTime);
            if (patrolWaitTimer > 0f) patrolWaitTimer = Mathf.Max(0f, patrolWaitTimer - Time.deltaTime);
            if (repelTimer > 0f) repelTimer = Mathf.Max(0f, repelTimer - Time.deltaTime);
            if (airlockAvoidCooldown > 0f) airlockAvoidCooldown = Mathf.Max(0f, airlockAvoidCooldown - Time.deltaTime);
            if (safeZoneAvoidCooldown > 0f) safeZoneAvoidCooldown = Mathf.Max(0f, safeZoneAvoidCooldown - Time.deltaTime);
            if (forcedTacticTimer > 0f) forcedTacticTimer = Mathf.Max(0f, forcedTacticTimer - Time.deltaTime);

            // Handle EMP Stun state immediately
            if (IsStunned)
            {
                CancelActiveAction();
                HaltMotion();
                fsm.Evaluate(true, false, false, rb.position, rb.position, false, false, false, Time.deltaTime);
                visualView?.SetAiState(facingDir, false, true);
                return;
            }

            // While executing an attack windup, dash, or door breach coroutine
            if (isPerformingAction)
            {
                SyncAgentToRigidBody();
                visualView?.SetAiState(facingDir, isDashing, false);
                return;
            }

            PlayerHealth targetHealth = FindSoloSurvivorTarget();
            bool hasTarget = targetHealth != null && targetHealth.IsAlive;
            Vector2 selfPos = rb.position;

            bool isEvacuation = GameManager.Instance != null && GameManager.Instance.CurrentState == GameSessionState.Evacuation;
            if (isEvacuation && !wasEvacuation)
            {
                wasEvacuation = true;
                isWaitingAtPatrol = false;
                patrolIndex = PickStartingPatrolIndex(selfPos, true);
                repathTimer = 0f;
            }

            // Hard safety pushout if Shade ever gets nudged into Airlock sanctuary bounds
            if (ShadeNavMeshWorld.IsPositionInAirlock(selfPos, 0.10f))
            {
                selfPos = ShadeNavMeshWorld.ClampOutsideAirlock(selfPos, selfPos - facingDir, 0.35f);
                rb.position = selfPos;
                transform.position = new Vector3(selfPos.x, selfPos.y, 0f);
                SnapAgentTo2DPosition(selfPos);
                EngageAlternateTactic(selfPos, isEvacuation);
            }

            Vector2 targetPos = hasTarget ? (Vector2)targetHealth.transform.position : selfPos;
            bool targetInAirlock = hasTarget && ShadeNavMeshWorld.IsPositionInAirlock(targetPos, 0.15f);
            bool nearAirlockEdge = ShadeNavMeshWorld.IsPositionInAirlock(selfPos, 1.45f);

            bool inSafeZone = SafeLightJunction.IsPositionInSafeZone(selfPos);
            bool inSubstationLight = ContestedPowerSubstation.IsPositionInPoweredZone(selfPos, out float substationDebuff, out Vector2 substationCenter);
            bool inDroneUvFlash = DroneController.IsFlashBurstHittingPosition(selfPos, out float droneUvDebuff);
            bool inStrongLight = inSafeZone || inSubstationLight || inDroneUvFlash;
            bool inLight = inStrongLight ||
                (LightingController.Current != null
                    ? LightingController.Current.IsLit(selfPos)
                    : LightingController.EvaluateSceneLightSources(selfPos));

            // Strong light repel pressure: drives AI Shade out of SafeLightJunction, Node A Substation, or active UV Flash
            if (inStrongLight)
            {
                safeZoneExposureTimer += Time.deltaTime;
                if (safeZoneExposureTimer >= safeZoneRepelTriggerSeconds && repelTimer <= 0f)
                {
                    if (inSafeZone)
                    {
                        repelFromPoint = FindNearestSafeLightCenter(selfPos);
                        if (hasTarget && SafeLightJunction.IsPositionInSafeZone(targetPos))
                        {
                            safeZoneAvoidCooldown = 6.5f;
                        }
                    }
                    else if (inDroneUvFlash && DroneController.Instance != null)
                    {
                        repelFromPoint = DroneController.Instance.transform.position;
                    }
                    else if (inSubstationLight)
                    {
                        repelFromPoint = substationCenter;
                    }
                    else
                    {
                        repelFromPoint = selfPos + facingDir * 1.5f;
                    }
                    repelTimer = safeZoneRepelDuration;
                    safeZoneExposureTimer = 0f;
                }
            }
            else
            {
                safeZoneExposureTimer = Mathf.Max(0f, safeZoneExposureTimer - Time.deltaTime);
            }

            visualView?.SetLightExposureVisual(inLight, inStrongLight);

            bool canSee = false;
            bool canHear = false;
            float effectiveSight = sightRange;
            if (isEvacuation) effectiveSight += 2.0f;
            if (hasTarget)
            {
                float dist = Vector2.Distance(selfPos, targetPos);
                canSee = dist <= effectiveSight && HasLineOfSight(selfPos, targetPos);

                if (cachedTargetHealthForCtrl != targetHealth)
                {
                    cachedTargetHealthForCtrl = targetHealth;
                    cachedTargetCtrl = targetHealth != null ? targetHealth.GetComponent<PlayerController>() : null;
                }
                PlayerController targetCtrl = cachedTargetCtrl;
                bool targetMoving = targetCtrl != null && targetCtrl.IsMoving;
                float hearRadius = targetMoving ? hearingMovingRange : hearingIdleRange;
                canHear = dist <= hearRadius;
            }

            // Airlock tactical breakoff: Shade cannot enter Airlock and never camps/stalls outside it
            if (targetInAirlock)
            {
                bool tryingAirlock = nearAirlockEdge || canSee || canHear ||
                    (fsm.HasLastKnownTarget && ShadeNavMeshWorld.IsPositionInAirlock(fsm.LastKnownTargetPosition, 0.35f));
                if (tryingAirlock && forcedTacticTimer <= 5.5f && (nearAirlockEdge || airlockAvoidCooldown <= 0f))
                {
                    EngageAlternateTactic(selfPos, isEvacuation);
                }
                if (nearAirlockEdge || airlockAvoidCooldown > 0f ||
                    (fsm.HasLastKnownTarget && ShadeNavMeshWorld.IsPositionInAirlock(fsm.LastKnownTargetPosition, 0.35f)))
                {
                    canSee = false;
                    canHear = false;
                }
            }
            else if (hasTarget && SafeLightJunction.IsPositionInSafeZone(targetPos) && safeZoneAvoidCooldown > 0f)
            {
                canSee = false;
                canHear = false;
            }

            MonsterState state = fsm.Evaluate(
                false,
                false,
                hasTarget,
                selfPos,
                targetPos,
                canSee,
                canHear,
                isEvacuation,
                Time.deltaTime,
                sightRange);

            if (previousState == MonsterState.Lurk && (state == MonsterState.Stalk || state == MonsterState.Attack))
            {
                visualView?.TriggerDetectionAlert();
            }
            previousState = state;

            // Counter-play: slash a deployed Recon Drone if it buzzes right inside Claw Slash range
            DroneController activeDrone = DroneController.Instance;
            if (activeDrone != null &&
                (activeDrone.IsFlightActive || !activeDrone.IsAtDockStation) &&
                !activeDrone.IsJammed &&
                slashTimer <= 0f &&
                repelTimer <= 0f)
            {
                Vector2 dronePos = activeDrone.transform.position;
                if (!ShadeNavMeshWorld.IsPositionInAirlock(dronePos, 0.05f) &&
                    !SafeLightJunction.IsPositionInSafeZone(dronePos) &&
                    Vector2.Distance(selfPos, dronePos) <= slashTriggerRange + 0.35f &&
                    HasLineOfSight(selfPos, dronePos))
                {
                    StartAction(ClawSlashRoutine(null, activeDrone));
                    return;
                }
            }

            // Evaluate offensive skill triggers when not repelled by Safe Light
            if (hasTarget && canSee && repelTimer <= 0f)
            {
                float distToTarget = Vector2.Distance(selfPos, targetPos);
                bool targetProtectedInSafeLight = SafeLightJunction.IsPositionInSafeZone(targetPos) ||
                    ShadeNavMeshWorld.IsPositionInAirlock(targetPos, 0.05f);

                if (distToTarget <= slashTriggerRange && slashTimer <= 0f && !targetProtectedInSafeLight)
                {
                    StartAction(ClawSlashRoutine(targetHealth));
                    return;
                }

                if (!inLight && !targetProtectedInSafeLight &&
                    dashTimer <= 0f &&
                    distToTarget >= dashMinRange && distToTarget <= dashMaxRange &&
                    HasDashClearLine(selfPos, targetPos))
                {
                    StartAction(ShadowDashRoutine(targetPos));
                    return;
                }
            }

            // Compute desired NavMesh speed and destination
            float rawSpeed = (state == MonsterState.Stalk || state == MonsterState.Attack ? stalkSpeed : lurkSpeed);
            bool isFrenzy = isEvacuation || (GameManager.Instance != null && GameManager.Instance.IsShadeFrenzyActive);
            if (isFrenzy)
            {
                rawSpeed *= 1.12f; // High-tension final-countdown / evacuation Hunt Frenzy
            }
            float lightMult = 1f;
            if (inSafeZone || inDroneUvFlash)
            {
                if (inSafeZone) lightMult = Mathf.Min(lightMult, safeZoneDebuffMultiplier);
                if (inDroneUvFlash) lightMult = Mathf.Min(lightMult, droneUvDebuff);
            }
            else if (inSubstationLight)
            {
                lightMult = Mathf.Min(lightMult, substationDebuff);
            }
            else if (inLight)
            {
                lightMult = lightDebuffMultiplier;
            }
            float baseSpeed = rawSpeed * Mathf.Min(externalSpeedMultiplier, lightMult);

            if (agent != null)
            {
                agent.speed = baseSpeed;
            }

            UpdateNavigationGoal(selfPos, state, targetPos, canSee, isEvacuation);
            StepNavigationSteering(selfPos, baseSpeed);

            bool isMoving = desiredVelocity2D.sqrMagnitude > 0.04f;
            if (isMoving)
            {
                facingDir = desiredVelocity2D.normalized;
                visualView?.PlayProximityStepCue(state == MonsterState.Stalk || state == MonsterState.Attack);
            }

            visualView?.SetAiState(facingDir, isMoving, false);
        }

        private void FixedUpdate()
        {
            if (ShouldPauseAI() || IsStunned || isDashing || isPerformingAction)
            {
                currentVelocity2D = Vector2.zero;
                return;
            }

            currentVelocity2D = Vector2.MoveTowards(currentVelocity2D, desiredVelocity2D, acceleration * Time.fixedDeltaTime);
            if (currentVelocity2D.sqrMagnitude > 0.0001f)
            {
                Vector2 nextPos = rb.position + currentVelocity2D * Time.fixedDeltaTime;
                if (ShadeNavMeshWorld.IsPositionInAirlock(nextPos, 0.28f))
                {
                    nextPos = ShadeNavMeshWorld.ClampOutsideAirlock(nextPos, rb.position, 0.28f);
                }
                rb.MovePosition(nextPos);
            }

            SyncAgentToRigidBody();
        }

        private bool ShouldPauseAI()
        {
            if (RoomLobbyUI.IsLobbyVisible || PauseMenuUI.IsPaused) return true;
            if (GameManager.Instance == null || !GameManager.Instance.IsPlaying) return true;
            return false;
        }

        private void HaltMotion()
        {
            desiredVelocity2D = Vector2.zero;
            currentVelocity2D = Vector2.zero;
            if (agent != null && agent.enabled && agent.isOnNavMesh)
            {
                agent.isStopped = true;
                agent.ResetPath();
                agent.nextPosition = new Vector3(rb.position.x, rb.position.y, 0f);
            }
            if (rb != null)
            {
                rb.linearVelocity = Vector2.zero;
            }
        }

        private void SyncAgentToRigidBody()
        {
            if (agent != null && agent.enabled && agent.isOnNavMesh)
            {
                agent.nextPosition = new Vector3(rb.position.x, rb.position.y, 0f);
            }
        }

        private void UpdateNavigationGoal(Vector2 selfPos, MonsterState state, Vector2 targetPos, bool canSee, bool isEvacuation)
        {
            if (agent == null || !agent.enabled) return;

            if (!agent.isOnNavMesh)
            {
                SnapAgentTo2DPosition(selfPos);
                if (!agent.isOnNavMesh) return;
            }

            agent.isStopped = false;

            if (repelTimer > 0f)
            {
                if (repathTimer <= 0f)
                {
                    Vector2 retreatTarget = FindBestRetreatPointOutsideAirlock(selfPos, repelFromPoint);
                    SetNavDestination(retreatTarget);
                    repathTimer = 0.25f;
                }
                return;
            }

            if (state == MonsterState.Stalk || state == MonsterState.Attack)
            {
                Vector2 chasePoint = canSee ? targetPos : fsm.LastKnownTargetPosition;
                if (ShadeNavMeshWorld.IsPositionInAirlock(chasePoint, 0.20f))
                {
                    EngageAlternateTactic(selfPos, isEvacuation);
                    return;
                }

                // If Shade reached last known noise/trail spot and target isn't visible, move on quickly
                if (!canSee && agent.hasPath && !agent.pathPending && agent.remainingDistance <= 0.65f)
                {
                    fsm.Tick(Time.deltaTime * 2.5f);
                }

                if (repathTimer <= 0f)
                {
                    SetNavDestination(chasePoint);
                    repathTimer = canSee ? 0.14f : 0.35f;
                }
                return;
            }

            // Active tactical flank / generator ambush route (triggered when Airlock or locked door forced a reroute)
            if (forcedTacticTimer > 0f)
            {
                if (Vector2.Distance(selfPos, forcedTacticGoal) <= 1.35f ||
                    (agent.hasPath && !agent.pathPending && agent.remainingDistance <= 0.55f))
                {
                    forcedTacticTimer = 0f;
                    patrolWaitTimer = isEvacuation ? 0.25f : 0.85f;
                }
                else
                {
                    if (repathTimer <= 0f || !agent.hasPath)
                    {
                        SetNavDestination(forcedTacticGoal);
                        repathTimer = 0.40f;
                    }
                    return;
                }
            }

            // Lurk patrol across station landmarks
            IReadOnlyList<Vector2> waypoints = ShadeNavMeshWorld.GetPatrolWaypoints(isEvacuation);
            if (waypoints.Count == 0) return;

            patrolIndex = Mathf.Clamp(patrolIndex, 0, waypoints.Count - 1);
            Vector2 currentGoal = waypoints[patrolIndex];
            if (cachedSampledPatrolIndex != patrolIndex || cachedSampledEvacMode != isEvacuation)
            {
                cachedSampledPatrolIndex = patrolIndex;
                cachedSampledEvacMode = isEvacuation;
                cachedSampledPatrolGoal = ShadeNavMeshWorld.TrySample2D(currentGoal, 3.0f, out Vector2 sampledGoal, agent.areaMask)
                    ? sampledGoal
                    : currentGoal;
            }
            Vector2 goalToCheck = cachedSampledPatrolGoal;

            if (isWaitingAtPatrol)
            {
                if (patrolWaitTimer > 0f)
                {
                    desiredVelocity2D = Vector2.zero;
                    agent.isStopped = true;
                    return;
                }
                isWaitingAtPatrol = false;
                patrolIndex = (patrolIndex + 1) % waypoints.Count;
                currentGoal = waypoints[patrolIndex];
                SetNavDestination(currentGoal);
                repathTimer = 0.45f;
                return;
            }

            bool arrivedAtPatrol = Vector2.Distance(selfPos, goalToCheck) <= 1.2f ||
                (agent.hasPath && !agent.pathPending && agent.remainingDistance <= Mathf.Max(agent.stoppingDistance + 0.15f, 0.50f));
            if (arrivedAtPatrol)
            {
                isWaitingAtPatrol = true;
                patrolWaitTimer = isEvacuation ? 0.35f : 1.05f;
                desiredVelocity2D = Vector2.zero;
                agent.isStopped = true;
                agent.ResetPath();
                return;
            }

            if (repathTimer <= 0f || !agent.hasPath)
            {
                SetNavDestination(currentGoal);
                repathTimer = 0.45f;
            }
        }

        private void SetNavDestination(Vector2 dest2D)
        {
            if (agent == null || !agent.isOnNavMesh) return;

            if (ShadeNavMeshWorld.IsPositionInAirlock(dest2D, 0.30f))
            {
                dest2D = ShadeNavMeshWorld.ClampOutsideAirlock(dest2D, rb.position, 0.55f);
            }

            if (ShadeNavMeshWorld.TrySample2D(dest2D, 3.0f, out Vector2 sampled, agent.areaMask))
            {
                if (ShadeNavMeshWorld.IsPositionInAirlock(sampled, 0.15f))
                {
                    sampled = ShadeNavMeshWorld.ClampOutsideAirlock(sampled, rb.position, 0.55f);
                }
                agent.SetDestination(new Vector3(sampled.x, sampled.y, 0f));
            }
            else
            {
                agent.SetDestination(new Vector3(dest2D.x, dest2D.y, 0f));
            }
        }

        private void StepNavigationSteering(Vector2 selfPos, float speed)
        {
            if (agent == null || !agent.enabled || !agent.isOnNavMesh || agent.isStopped)
            {
                desiredVelocity2D = Vector2.zero;
                return;
            }

            Vector3 desired3 = agent.desiredVelocity;
            Vector2 steer = new Vector2(desired3.x, desired3.y);

            if (steer.sqrMagnitude < 0.001f && agent.hasPath && agent.remainingDistance > agent.stoppingDistance)
            {
                Vector3 nextCorner = agent.steeringTarget;
                Vector2 toCorner = new Vector2(nextCorner.x - selfPos.x, nextCorner.y - selfPos.y);
                if (toCorner.sqrMagnitude > 0.001f)
                {
                    steer = toCorner.normalized * speed;
                }
            }

            desiredVelocity2D = steer.sqrMagnitude > 0.001f ? Vector2.ClampMagnitude(steer, speed) : Vector2.zero;

            // 1 & 2. Single CircleCastNonAlloc door check ahead (throttled to ~10 Hz)
            if (desiredVelocity2D.sqrMagnitude > 0.05f && Time.time >= nextDoorAheadCheckTime)
            {
                nextDoorAheadCheckTime = Time.time + 0.1f;
                int hitCount = Physics2D.CircleCastNonAlloc(selfPos, 0.28f, desiredVelocity2D.normalized, rayBuffer, doorCheckDistance, interactableMask);
                for (int i = 0; i < hitCount; i++)
                {
                    Collider2D col = rayBuffer[i].collider;
                    if (col == null) continue;

                    DoorController doorCtrl = col.GetComponentInParent<DoorController>();
                    if (doorCtrl != null && !doorCtrl.IsOpen)
                    {
                        if (doorCtrl.BlocksMonsterInteraction || doorCtrl.IsNodeBControlledDoor)
                        {
                            EngageAlternateTactic(selfPos, wasEvacuation, blockedDirection: desiredVelocity2D.normalized);
                            return;
                        }
                        StartAction(BreachDoorRoutine(doorCtrl, desiredVelocity2D.normalized));
                        return;
                    }

                    Door legacyDoor = col.GetComponentInParent<Door>();
                    if (legacyDoor != null && !legacyDoor.IsOpen)
                    {
                        StartAction(BreachDoorRoutine(legacyDoor, desiredVelocity2D.normalized));
                        return;
                    }
                }
            }

            // 3. Universal anti-stuck safeguard across Lurk, Stalk, and Repel
            if (!isWaitingAtPatrol && desiredVelocity2D.sqrMagnitude > 0.04f)
            {
                stuckCheckTimer += Time.deltaTime;
                if (stuckCheckTimer >= 1.05f)
                {
                    if ((selfPos - lastStuckSamplePos).sqrMagnitude < 0.08f)
                    {
                        fsm?.ClearLastKnownTarget();
                        repelTimer = 0f;
                        EngageAlternateTactic(selfPos, wasEvacuation, blockedDirection: desiredVelocity2D.normalized);
                        SnapAgentTo2DPosition(selfPos);
                    }
                    lastStuckSamplePos = selfPos;
                    stuckCheckTimer = 0f;
                }
            }
            else
            {
                stuckCheckTimer = 0f;
                lastStuckSamplePos = selfPos;
            }
        }

        private bool TryFindLockedDoorAhead(Vector2 selfPos, Vector2 dir, out DoorController lockedDoor)
        {
            lockedDoor = null;
            int hitCount = Physics2D.CircleCastNonAlloc(selfPos, 0.28f, dir, rayBuffer, doorCheckDistance, interactableMask);
            for (int i = 0; i < hitCount; i++)
            {
                Collider2D col = rayBuffer[i].collider;
                if (col == null) continue;

                DoorController doorCtrl = col.GetComponentInParent<DoorController>();
                if (doorCtrl != null && !doorCtrl.IsOpen && (doorCtrl.BlocksMonsterInteraction || doorCtrl.IsNodeBControlledDoor))
                {
                    lockedDoor = doorCtrl;
                    return true;
                }
            }
            return false;
        }

        private Vector2 FindBestRetreatPointOutsideAirlock(Vector2 selfPos, Vector2 dangerOrigin)
        {
            Vector2 away = selfPos - dangerOrigin;
            if (away.sqrMagnitude < 0.01f) away = -facingDir;
            away.Normalize();

            float[] angles = { 0f, 45f, -45f, 90f, -90f, 135f, -135f };
            Vector2 bestPoint = selfPos + away * 7.5f;
            float bestScore = float.MinValue;

            for (int i = 0; i < angles.Length; i++)
            {
                float rad = angles[i] * Mathf.Deg2Rad;
                Vector2 dir = new Vector2(
                    away.x * Mathf.Cos(rad) - away.y * Mathf.Sin(rad),
                    away.x * Mathf.Sin(rad) + away.y * Mathf.Cos(rad));
                Vector2 candidate = selfPos + dir * 7.0f;
                if (ShadeNavMeshWorld.IsPositionInAirlock(candidate, 0.35f)) continue;
                if (ShadeNavMeshWorld.TrySample2D(candidate, 2.5f, out Vector2 sampled, agent != null ? agent.areaMask : NavMesh.AllAreas))
                {
                    if (ShadeNavMeshWorld.IsPositionInAirlock(sampled, 0.25f)) continue;
                    float score = Vector2.Distance(sampled, dangerOrigin) - Mathf.Abs(angles[i]) * 0.015f;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestPoint = sampled;
                    }
                }
            }

            return ShadeNavMeshWorld.ClampOutsideAirlock(bestPoint, selfPos, 0.55f);
        }

        private void EngageAlternateTactic(Vector2 selfPos, bool isEvacuation, Vector2? blockedDirection = null)
        {
            fsm?.ClearLastKnownTarget();
            airlockAvoidCooldown = Mathf.Max(airlockAvoidCooldown, 8.5f);

            Vector2 chosen = SelectAlternateTacticGoal(selfPos, isEvacuation, blockedDirection);
            forcedTacticGoal = chosen;
            forcedTacticTimer = 7.5f;
            patrolWaitTimer = 0f;
            repathTimer = 0f;

            IReadOnlyList<Vector2> patrolPts = ShadeNavMeshWorld.GetPatrolWaypoints(isEvacuation);
            float bestDistSqr = float.MaxValue;
            for (int i = 0; i < patrolPts.Count; i++)
            {
                float d2 = (patrolPts[i] - chosen).sqrMagnitude;
                if (d2 < bestDistSqr)
                {
                    bestDistSqr = d2;
                    patrolIndex = i;
                }
            }

            if (agent != null && agent.enabled && agent.isOnNavMesh)
            {
                agent.ResetPath();
                agent.isStopped = false;
                SetNavDestination(chosen);
            }

            if (Time.time - lastTacticAlertTime > 8.0f)
            {
                lastTacticAlertTime = Time.time;
                visualView?.TriggerDetectionAlert();
            }
        }

        private Vector2 SelectAlternateTacticGoal(Vector2 selfPos, bool isEvacuation, Vector2? blockedDirection)
        {
            var candidates = new List<Vector2>();

            // Priority 1 (Normal Play): Ambush unrepaired generators to cut off returning Survivors
            if (!isEvacuation)
            {
                if (cachedStations == null || cachedStations.Length == 0)
                {
                    cachedStations = FindObjectsByType<StationRepair>(FindObjectsInactive.Exclude);
                }

                for (int i = 0; i < cachedStations.Length; i++)
                {
                    StationRepair st = cachedStations[i];
                    if (st == null || !st.gameObject.activeInHierarchy || !st.IsActiveForMatch || st.IsCompleted) continue;
                    Vector2 p = st.transform.position;
                    if (ShadeNavMeshWorld.IsPositionInAirlock(p, 0.5f)) continue;
                    if (Vector2.Distance(selfPos, p) >= 6.5f)
                    {
                        candidates.Add(p);
                    }
                }
            }

            // Priority 2: Station corridors / opposite bypass flanks from Airlock
            IReadOnlyList<Vector2> landmarks = ShadeNavMeshWorld.GetPatrolWaypoints(isEvacuation);
            for (int i = 0; i < landmarks.Count; i++)
            {
                Vector2 p = landmarks[i];
                if (ShadeNavMeshWorld.IsPositionInAirlock(p, 0.5f)) continue;
                float dist = Vector2.Distance(selfPos, p);
                if (dist < 6.5f) continue;

                // Skip points directly through a blocked direction if very close along that ray
                if (blockedDirection.HasValue && dist < 12f && Vector2.Dot((p - selfPos).normalized, blockedDirection.Value) > 0.72f)
                {
                    continue;
                }
                candidates.Add(p);
            }

            // Filter to NavMesh-reachable points first so Shade doesn't pick behind a permanently blocked boundary
            if (candidates.Count > 1 && agent != null && agent.isOnNavMesh)
            {
                var reachable = new List<Vector2>();
                var checkPath = new NavMeshPath();
                Vector3 start3 = new Vector3(selfPos.x, selfPos.y, 0f);
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (ShadeNavMeshWorld.TrySample2D(candidates[i], 3.0f, out Vector2 sampledP, agent.areaMask) &&
                        !ShadeNavMeshWorld.IsPositionInAirlock(sampledP, 0.25f) &&
                        NavMesh.CalculatePath(start3, new Vector3(sampledP.x, sampledP.y, 0f), agent.areaMask, checkPath) &&
                        checkPath.status == NavMeshPathStatus.PathComplete)
                    {
                        reachable.Add(sampledP);
                    }
                }
                if (reachable.Count > 0)
                {
                    candidates = reachable;
                }
            }

            if (candidates.Count == 0)
            {
                return selfPos.y >= 13f ? new Vector2(-14.5f, 25.5f) : new Vector2(0f, -18.5f);
            }

            // Rotate deterministically across distinct valid sectors so Shade varies flanks smoothly
            tacticRotateCursor = (tacticRotateCursor + 1) % candidates.Count;
            return candidates[tacticRotateCursor];
        }

        private bool TryFindClosedDoorAhead(Vector2 selfPos, Vector2 dir, out MonoBehaviour closedDoor)
        {
            closedDoor = null;
            int hitCount = Physics2D.CircleCastNonAlloc(selfPos, 0.28f, dir, rayBuffer, doorCheckDistance, interactableMask);

            for (int i = 0; i < hitCount; i++)
            {
                Collider2D col = rayBuffer[i].collider;
                if (col == null) continue;

                DoorController doorCtrl = col.GetComponentInParent<DoorController>();
                if (doorCtrl != null && !doorCtrl.IsOpen && !doorCtrl.BlocksMonsterInteraction && !doorCtrl.IsNodeBControlledDoor)
                {
                    closedDoor = doorCtrl;
                    return true;
                }

                Door legacyDoor = col.GetComponentInParent<Door>();
                if (legacyDoor != null && !legacyDoor.IsOpen)
                {
                    closedDoor = legacyDoor;
                    return true;
                }
            }

            return false;
        }

        private IEnumerator BreachDoorRoutine(MonoBehaviour doorComp, Vector2 doorDir)
        {
            isPerformingAction = true;
            HaltMotion();
            facingDir = doorDir;

            visualView?.TriggerDoorScratchFeedback(doorDir);
            yield return new WaitForSeconds(doorBreachDuration * 0.45f);

            if (!IsStunned && !ShouldPauseAI())
            {
                visualView?.TriggerDoorScratchFeedback(doorDir);
            }

            yield return new WaitForSeconds(doorBreachDuration * 0.55f);

            if (!IsStunned && !ShouldPauseAI() && doorComp != null)
            {
                if (doorComp is DoorController dc && !dc.IsOpen)
                {
                    dc.ServerForceToggleByAI();
                }
                else if (doorComp is Door ld && !ld.IsOpen)
                {
                    ld.Interact(gameObject);
                }
            }

            yield return new WaitForSeconds(0.12f);
            repathTimer = 0f;
            isPerformingAction = false;
            actionCoroutine = null;
        }

        private IEnumerator ClawSlashRoutine(PlayerHealth initialTarget, DroneController droneTarget = null)
        {
            isPerformingAction = true;
            HaltMotion();

            Vector2 origin = rb.position;
            Vector2 aimDir = initialTarget != null
                ? ((Vector2)initialTarget.transform.position - origin).normalized
                : (droneTarget != null ? ((Vector2)droneTarget.transform.position - origin).normalized : facingDir);
            if (aimDir.sqrMagnitude < 0.001f) aimDir = facingDir;

            facingDir = aimDir;
            visualView?.TriggerAttackTelegraphFeedback(aimDir, false);

            // Track target slightly during early wind-up, then commit final strike line so player can dodge
            float trackTime = slashWindupDuration * 0.55f;
            float commitTime = slashWindupDuration * 0.45f;
            float elapsed = 0f;

            while (elapsed < trackTime)
            {
                if (IsStunned || ShouldPauseAI()) { AbortAction(); yield break; }
                elapsed += Time.deltaTime;
                Transform trackTransform = initialTarget != null
                    ? initialTarget.transform
                    : (droneTarget != null ? droneTarget.transform : null);
                if (trackTransform != null)
                {
                    Vector2 updated = ((Vector2)trackTransform.position - rb.position).normalized;
                    if (updated.sqrMagnitude > 0.001f)
                    {
                        aimDir = updated;
                        facingDir = aimDir;
                    }
                }
                yield return null;
            }

            yield return new WaitForSeconds(commitTime);
            if (IsStunned || ShouldPauseAI()) { AbortAction(); yield break; }

            slashTimer = slashCooldown;
            origin = rb.position;
            Vector2 attackCenter = origin + (aimDir * (slashTriggerRange * 0.55f));

            bool hitSurvivor = false;
            var hitTargets = new HashSet<PlayerHealth>();
            var hitDrones = new HashSet<DroneController>();
            Collider2D[] hits = Physics2D.OverlapCircleAll(attackCenter, slashHitRadius);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider2D col = hits[i];
                if (col == null || col.gameObject == gameObject) continue;

                DroneController drone = col.GetComponent<DroneController>();
                if (drone == null) drone = col.GetComponentInParent<DroneController>();
                if (drone != null && hitDrones.Add(drone) &&
                    (drone.IsFlightActive || !drone.IsAtDockStation) &&
                    !drone.IsJammed &&
                    !IsSlashOccludedByObstacle(origin, drone.transform.position))
                {
                    drone.ApplyShadeJam();
                    hitSurvivor = true;
                    continue;
                }

                PlayerHealth targetHealth = col.GetComponent<PlayerHealth>();
                if (targetHealth == null) targetHealth = col.GetComponentInParent<PlayerHealth>();
                if (targetHealth == null || targetHealth.IsDead || targetHealth.IsEscaped || !hitTargets.Add(targetHealth)) continue;

                if (targetHealth.TryGetComponent(out PlayerController targetCtrl) && targetCtrl.IsMonster) continue;

                Vector2 tPos = targetHealth.transform.position;
                if (ShadeNavMeshWorld.IsPositionInAirlock(tPos, 0.05f) || SafeLightJunction.IsPositionInSafeZone(tPos)) continue;
                if (IsSlashOccludedByObstacle(origin, tPos)) continue;

                Vector2 pushDir = ((Vector2)targetHealth.transform.position - origin).normalized;
                if (pushDir.sqrMagnitude < 0.001f) pushDir = aimDir;

                if (targetHealth.IsAlive)
                {
                    targetHealth.TakeDamage(slashDamage);
                    hitSurvivor = true;
                    GameManager.Instance?.RecordShadeSlashHit(GameManager.OfflineShadeKey);
                    if (targetHealth.TryGetComponent(out PlayerController targetPc))
                    {
                        targetPc.ApplyHitImpulse(pushDir, force: 2.4f, staggerDuration: 0.18f, slowMultiplier: 0.45f);
                    }
                }
            }

            visualView?.PlaySlashEffect(attackCenter, aimDir, hitSurvivor);

            // Fair post-slash recovery pause so solo players can react & break distance
            yield return new WaitForSeconds(slashRecoveryDuration);

            isPerformingAction = false;
            actionCoroutine = null;
        }

        private bool IsSlashOccludedByObstacle(Vector2 from, Vector2 to)
        {
            if ((to - from).sqrMagnitude < 0.04f) return false;
            RaycastHit2D[] blockers = Physics2D.LinecastAll(from, to, obstacleAndDoorMask);
            for (int i = 0; i < blockers.Length; i++)
            {
                Collider2D col = blockers[i].collider;
                if (col == null || col.isTrigger || col.gameObject == gameObject) continue;
                if (col.GetComponent<PlayerController>() != null || col.GetComponentInParent<PlayerController>() != null) continue;
                DoorController door = col.GetComponentInParent<DoorController>();
                if (door != null)
                {
                    if (!door.IsOpen) return true;
                    continue;
                }
                return true;
            }
            return false;
        }

        private IEnumerator ShadowDashRoutine(Vector2 targetPosSnapshot)
        {
            isPerformingAction = true;
            HaltMotion();

            Vector2 startPos = rb.position;
            Vector2 dashDir = (targetPosSnapshot - startPos).normalized;
            if (dashDir.sqrMagnitude < 0.001f) dashDir = facingDir;

            facingDir = dashDir;
            visualView?.TriggerAttackTelegraphFeedback(dashDir, true);

            yield return new WaitForSeconds(dashWindupDuration);
            if (IsStunned || ShouldPauseAI()) { AbortAction(); yield break; }

            dashTimer = dashCooldown;
            startPos = rb.position;
            Vector2 targetPos = ComputeDashTargetPos(startPos, dashDir);

            isDashing = true;
            visualView?.PlayDashEffect(startPos, targetPos, dashDuration);

            float elapsed = 0f;
            var waitFixed = new WaitForFixedUpdate();
            while (elapsed < dashDuration)
            {
                yield return waitFixed;
                if (IsStunned || ShouldPauseAI())
                {
                    isDashing = false;
                    AbortAction();
                    yield break;
                }

                elapsed += Time.fixedDeltaTime;
                float t = Mathf.Clamp01(elapsed / dashDuration);
                float curve = 1f - (1f - t) * (1f - t);
                Vector2 newPos = Vector2.Lerp(startPos, targetPos, curve);
                rb.MovePosition(newPos);
            }

            rb.MovePosition(targetPos);
            rb.linearVelocity = Vector2.zero;
            isDashing = false;

            SnapAgentTo2DPosition(targetPos);
            ApplyDashLandingImpulse(targetPos, dashDir);

            yield return new WaitForSeconds(dashLandingPause);
            isPerformingAction = false;
            actionCoroutine = null;
        }

        private void ApplyDashLandingImpulse(Vector2 landingPos, Vector2 dashDir)
        {
            Collider2D[] colliders = Physics2D.OverlapCircleAll(landingPos, 0.90f);
            var hitTargets = new HashSet<PlayerHealth>();
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider2D col = colliders[i];
                if (col == null || col.gameObject == gameObject) continue;

                PlayerHealth targetHealth = col.GetComponent<PlayerHealth>();
                if (targetHealth == null) targetHealth = col.GetComponentInParent<PlayerHealth>();
                if (targetHealth == null || !targetHealth.IsAlive || !hitTargets.Add(targetHealth)) continue;

                if (targetHealth.TryGetComponent(out PlayerController targetCtrl) && targetCtrl.IsMonster) continue;

                Vector2 tPos = targetHealth.transform.position;
                if (ShadeNavMeshWorld.IsPositionInAirlock(tPos, 0.05f) ||
                    SafeLightJunction.IsPositionInSafeZone(tPos) ||
                    IsSlashOccludedByObstacle(landingPos, tPos))
                {
                    continue;
                }

                Vector2 pushDir = (tPos - landingPos).normalized;
                if (pushDir.sqrMagnitude < 0.001f) pushDir = dashDir;

                if (targetHealth.TryGetComponent(out PlayerController targetPc))
                {
                    targetPc.ApplyHitImpulse(pushDir, force: 2.0f, staggerDuration: 0.25f, slowMultiplier: 0.50f);
                }
            }
        }

        private Vector2 ComputeDashTargetPos(Vector2 startPos, Vector2 dashDir)
        {
            float castRadius = 0.32f;
            var filter = new ContactFilter2D
            {
                useTriggers = false,
                useLayerMask = true,
                layerMask = dashBlockingMask
            };

            int hitCount = Physics2D.CircleCast(startPos, castRadius, dashDir, filter, rayBuffer, dashDistance);
            float minDist = dashDistance;

            for (int i = 0; i < hitCount; i++)
            {
                Collider2D col = rayBuffer[i].collider;
                if (col == null || col.isTrigger || col.gameObject == gameObject) continue;
                if (col.GetComponentInParent<PlayerController>() != null) continue;

                if (rayBuffer[i].distance < minDist)
                {
                    minDist = rayBuffer[i].distance;
                }
            }

            float actualDist = minDist < dashDistance ? Mathf.Max(0.2f, minDist - 0.1f) : dashDistance;
            Vector2 candidateEnd = startPos + (dashDir * actualDist);
            return ShadeNavMeshWorld.ClampDashBeforeAirlock(startPos, candidateEnd, 0.30f);
        }

        private bool HasLineOfSight(Vector2 from, Vector2 to)
        {
            int count = Physics2D.LinecastNonAlloc(from, to, rayBuffer, obstacleAndDoorMask);
            for (int i = 0; i < count; i++)
            {
                Collider2D col = rayBuffer[i].collider;
                if (col == null || col.isTrigger || col.gameObject == gameObject) continue;
                if (col.GetComponent<PlayerController>() != null || col.GetComponentInParent<PlayerController>() != null) continue;

                DoorController dc = col.GetComponentInParent<DoorController>();
                if (dc != null)
                {
                    if (!dc.IsOpen) return false;
                    continue;
                }

                Door ld = col.GetComponentInParent<Door>();
                if (ld != null)
                {
                    if (!ld.IsOpen) return false;
                    continue;
                }

                return false;
            }

            return true;
        }

        private bool HasDashClearLine(Vector2 from, Vector2 to)
        {
            if (ShadeNavMeshWorld.IsSegmentCrossingAirlock(from, to, 0.30f))
            {
                return false;
            }

            Vector2 dir = (to - from).normalized;
            float dist = Vector2.Distance(from, to);
            var filter = new ContactFilter2D
            {
                useTriggers = false,
                useLayerMask = true,
                layerMask = dashBlockingMask
            };

            int count = Physics2D.CircleCast(from, 0.30f, dir, filter, rayBuffer, dist);
            for (int i = 0; i < count; i++)
            {
                Collider2D col = rayBuffer[i].collider;
                if (col == null || col.isTrigger || col.gameObject == gameObject) continue;
                if (col.GetComponentInParent<PlayerController>() != null) continue;
                return false;
            }

            return true;
        }

        private PlayerHealth FindSoloSurvivorTarget()
        {
            PlayerHealth best = null;
            float bestDistSqr = float.MaxValue;
            Vector2 myPos = rb.position;

            var players = PlayerHealth.ActivePlayers;
            for (int i = 0; i < players.Count; i++)
            {
                PlayerHealth ph = players[i];
                if (ph == null || !ph.IsAlive || ph.IsEscaped) continue;
                if (ph.TryGetComponent(out PlayerController ctrl) && ctrl.IsMonster) continue;

                float d2 = ((Vector2)ph.transform.position - myPos).sqrMagnitude;
                if (d2 < bestDistSqr)
                {
                    bestDistSqr = d2;
                    best = ph;
                }
            }

            return best;
        }

        private static Vector2 FindNearestSafeLightCenter(Vector2 pos)
        {
            var junctions = SafeLightJunction.ActiveJunctions;
            Vector2 closest = pos;
            float bestDistSqr = float.MaxValue;

            for (int i = 0; i < junctions.Count; i++)
            {
                var j = junctions[i];
                if (j == null) continue;
                float d2 = ((Vector2)j.transform.position - pos).sqrMagnitude;
                if (d2 < bestDistSqr)
                {
                    bestDistSqr = d2;
                    closest = j.transform.position;
                }
            }

            return closest;
        }

        private static int PickStartingPatrolIndex(Vector2 pos, bool isEvacuation = false)
        {
            IReadOnlyList<Vector2> points = ShadeNavMeshWorld.GetPatrolWaypoints(isEvacuation);
            int bestIdx = 0;
            float bestDistSqr = float.MaxValue;

            for (int i = 0; i < points.Count; i++)
            {
                float d2 = (points[i] - pos).sqrMagnitude;
                if (d2 < bestDistSqr)
                {
                    bestDistSqr = d2;
                    bestIdx = i;
                }
            }

            return bestIdx;
        }

        private void StartAction(IEnumerator routine)
        {
            if (actionCoroutine != null)
            {
                StopCoroutine(actionCoroutine);
            }
            actionCoroutine = StartCoroutine(routine);
        }

        private void CancelActiveAction()
        {
            if (actionCoroutine != null)
            {
                StopCoroutine(actionCoroutine);
                actionCoroutine = null;
            }
            isPerformingAction = false;
            isDashing = false;
            visualView?.CancelSkillVisuals();
        }

        private void AbortAction()
        {
            isPerformingAction = false;
            isDashing = false;
            actionCoroutine = null;
            visualView?.CancelSkillVisuals();
        }

        /// <summary>
        /// Draws the AI Shade toward a localized sound event (sprint footsteps, door toggle, minigame fault)
        /// when not currently stunned, repelled, or actively maintaining visual line-of-sight on a victim.
        /// </summary>
        public void InvestigateNoise(Vector2 noiseWorldPos, float durationSeconds = 4.8f)
        {
            if (IsNetworkSessionActive || fsm == null || IsStunned || repelTimer > 0f) return;
            if (ShouldPauseAI() || isPerformingAction) return;

            if (fsm.CurrentState == MonsterState.Attack) return;
            if (!TryFilterNoisePosition(noiseWorldPos, out Vector2 filteredPos)) return;

            fsm.SetLastKnownTarget(filteredPos, durationSeconds);
            repathTimer = 0f;
        }
    }
}
