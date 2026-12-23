using System;
using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using TheLastSignal.Core;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Environment.Interactables;
using TheLastSignal.Entities.Player;
using TheLastSignal.Systems.Lighting;
using TheLastSignal.UI;

namespace TheLastSignal.Entities.Monster
{
    /// <summary>
    /// Core combat controller for The Shade (Monster / Apex Predator role).
    /// Features:
    /// 1. Claw Slash [M1 / F]: 50 DMG (exactly 2 hits to down a 100 HP Survivor), 0.7s cooldown, 1.8m strike arc.
    /// 2. Shadow Dash [M2 / SPACE]: 4.5m rapid dash in 0.18s, 6.0s cooldown, obstacle collision raycasting.
    /// 3. Lighting & Stun integration: 125% speed in darkness, 70% speed under light, 0% speed while EMP stunned.
    /// 4. Server-authoritative with offline single-player fallback.
    /// 5. Debug Hotkey [F7 / F8] to toggle The Shade role instantly in editor / solo practice.
    /// </summary>
    [RequireComponent(typeof(PlayerController))]
    public class ShadeCombatController : NetworkBehaviour
    {
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        [Header("Claw Slash Tunables (2 Hits to Down)")]
        [SerializeField] private float slashDamage = 20.0f;
        [SerializeField] private float slashCooldown = 0.7f;
        [SerializeField] private float slashRange = 1.8f;

        [Header("Shadow Dash Tunables")]
        [SerializeField] private float dashCooldown = 6.0f;
        [SerializeField] private float dashDistance = 4.5f;
        [SerializeField] private float dashDuration = 0.18f;

        [Header("Skill 3: Shadow Blackout Pulse [Q]")]
        [SerializeField] private float blackoutCooldown = 20.0f;
        [SerializeField] private float blackoutDuration = 8.0f;
        [SerializeField] private float blackoutRadius = 11.0f;

        [Header("Layer Masks")]
        [SerializeField] private LayerMask obstacleLayer;

        private PlayerController playerController;
        private PlayerHealth playerHealth;
        private ShadeStunState stunState;
        private ShadeVisualView visualView;

        private float slashTimer = 0f;
        private float dashTimer = 0f;
        private float blackoutTimer = 0f;
        private float blackoutActiveRemaining = 0f;
        private float slashBufferTimer = 0f;
        private float dashBufferTimer = 0f;
        private const float InputBufferWindow = 0.15f;
        private bool isDashing = false;
        private bool isExposedToLight = false;
        private bool isInStrongLight = false;
        private PlayerHealth nearestSurvivor = null;
        private float serverNextSlashTime = 0f;
        private float serverNextDashTime = 0f;
        private float serverNextBlackoutTime = 0f;
        private float downedBleedoutDrain = 30f;
        private float darknessSpeedMult = 1.15f;
        private float lightSlowMult = 0.72f;
        private float strongLightSlowCap = 0.60f;
        private static readonly System.Collections.Generic.Dictionary<UnityEngine.Rendering.Universal.Light2D, float> dimmedLightOriginalIntensities =
            new System.Collections.Generic.Dictionary<UnityEngine.Rendering.Universal.Light2D, float>();
        private static readonly System.Collections.Generic.Dictionary<UnityEngine.Rendering.Universal.Light2D, int> dimmedLightRefCounts =
            new System.Collections.Generic.Dictionary<UnityEngine.Rendering.Universal.Light2D, int>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticBlackoutState()
        {
            dimmedLightOriginalIntensities.Clear();
            dimmedLightRefCounts.Clear();
        }

        public static void RestoreAllDimmedLights()
        {
            foreach (var kv in dimmedLightOriginalIntensities)
            {
                if (kv.Key != null)
                {
                    kv.Key.intensity = kv.Value;
                }
            }
            dimmedLightOriginalIntensities.Clear();
            dimmedLightRefCounts.Clear();
        }

        // Public accessors for HUD
        public float SlashDamage => slashDamage;
        public float SlashCooldown => slashCooldown;
        public float SlashCooldownRemaining => Mathf.Max(0f, slashTimer);
        public float DashCooldown => dashCooldown;
        public float DashCooldownRemaining => Mathf.Max(0f, dashTimer);
        public float DashCooldownPercent => dashCooldown > 0.01f ? Mathf.Clamp01(dashTimer / dashCooldown) : 0f;
        public float BlackoutCooldown => blackoutCooldown;
        public float BlackoutCooldownRemaining => Mathf.Max(0f, blackoutTimer);
        public float BlackoutActiveRemaining => Mathf.Max(0f, blackoutActiveRemaining);
        public float BlackoutRadius => blackoutRadius;
        public bool IsDashing => isDashing;
        public bool IsExposedToLight => isExposedToLight;
        public bool IsInStrongLight => isInStrongLight;
        public bool IsStunned => stunState != null && stunState.IsStunned;
        public float StunRemaining => stunState != null ? stunState.StunRemaining : 0f;
        public PlayerHealth NearestSurvivorInRange => nearestSurvivor;

        public event Action OnSlashPerformed;
        public event Action OnDashPerformed;

        private void Awake()
        {
            playerController = GetComponent<PlayerController>();
            playerHealth = GetComponent<PlayerHealth>();
            stunState = GetComponent<ShadeStunState>();

            visualView = GetComponent<ShadeVisualView>();
            if (visualView == null)
            {
                visualView = gameObject.AddComponent<ShadeVisualView>();
            }

            obstacleLayer = LayerMask.GetMask("Obstacle", "Default", "Interactable");
            ApplyBalanceConfigValues();
            TheLastSignal.Core.Backend.GameBalanceRuntime.OnBalanceConfigApplied -= HandleBalanceConfigApplied;
            TheLastSignal.Core.Backend.GameBalanceRuntime.OnBalanceConfigApplied += HandleBalanceConfigApplied;

            if (stunState != null)
            {
                stunState.OnStunStateChanged += HandleStunStateChanged;
            }
        }

        private void HandleBalanceConfigApplied(TheLastSignal.Core.Backend.MatchBalanceConfig _)
        {
            ApplyBalanceConfigValues();
        }

        private void ApplyBalanceConfigValues()
        {
            var cfg = TheLastSignal.Core.Backend.GameBalanceRuntime.Active;
            if (cfg == null) return;

            slashDamage = cfg.shadePvpSlashDamage;
            slashCooldown = cfg.shadePvpSlashCooldownSec;
            slashRange = cfg.shadePvpSlashRange;
            downedBleedoutDrain = cfg.shadePvpDownedBleedoutDamageSec;
            dashCooldown = cfg.shadePvpDashCooldownSec;
            dashDistance = cfg.shadePvpDashDistance;
            dashDuration = cfg.shadePvpDashDurationSec;
            darknessSpeedMult = cfg.shadePvpDarknessSpeedMultiplier;
            lightSlowMult = cfg.shadePvpLightSlowMultiplier;
            strongLightSlowCap = cfg.shadePvpStrongLightSlowMultiplier;
        }

        public override void OnDestroy()
        {
            TheLastSignal.Core.Backend.GameBalanceRuntime.OnBalanceConfigApplied -= HandleBalanceConfigApplied;
            if (stunState != null)
            {
                stunState.OnStunStateChanged -= HandleStunStateChanged;
            }
            base.OnDestroy();
        }

        private Coroutine activeDashCoroutine;
        private Coroutine delayedShockwaveCoroutine;

        private void HandleStunStateChanged(bool stunned)
        {
            if (stunned)
            {
                slashBufferTimer = 0f;
                dashBufferTimer = 0f;

                if (activeDashCoroutine != null)
                {
                    StopCoroutine(activeDashCoroutine);
                    activeDashCoroutine = null;
                }
                if (delayedShockwaveCoroutine != null)
                {
                    StopCoroutine(delayedShockwaveCoroutine);
                    delayedShockwaveCoroutine = null;
                }
                isDashing = false;

                if (playerController != null && (!IsNetworkSessionActive || IsOwner))
                {
                    playerController.SpeedMultiplier = 0f;
                    playerController.IsMovementLocked = true;
                }
            }
            else
            {
                if (playerController != null && (!IsNetworkSessionActive || IsOwner))
                {
                    playerController.IsMovementLocked = false;
                }
            }
        }

        private void OnDisable()
        {
            if (playerController != null)
            {
                playerController.SpeedMultiplier = 1.0f;
            }
            if (dimmedLightOriginalIntensities.Count > 0)
            {
                RestoreAllDimmedLights();
            }
        }

        private void Update()
        {
            // Debug toggle hotkey: F7 or F8 toggles The Shade on local player (Editor/Debug only)
            CheckDebugToggleHotkey();

            // Only active when playing as The Shade
            if (playerController == null || !playerController.IsMonster)
            {
                return;
            }

            // Update timers
            if (slashTimer > 0f) slashTimer -= Time.deltaTime;
            if (dashTimer > 0f) dashTimer -= Time.deltaTime;
            if (blackoutTimer > 0f) blackoutTimer -= Time.deltaTime;
            if (blackoutActiveRemaining > 0f) blackoutActiveRemaining -= Time.deltaTime;

            // Update nearest target detection
            UpdateTargetDetection();

            // Authority check for local input and lighting speed adjustments
            if (IsNetworkSessionActive && !IsOwner)
            {
                return;
            }

            // Light exposure & speed debuff evaluation
            UpdateLightExposureSpeed();

            // Stun & LifeState guard
            if (IsStunned || (playerHealth != null && !playerHealth.IsAlive))
            {
                slashBufferTimer = 0f;
                dashBufferTimer = 0f;
                return;
            }

            // UI / Game-state input guard
            if (RoomLobbyUI.IsLobbyVisible ||
                PauseMenuUI.IsPaused ||
                HUDManager.IsAnyGameplayModalOpen ||
                SurvivorChatUI.IsTyping ||
                HUDManager.IsEndMatchVisible ||
                (GameManager.Instance != null && !GameManager.Instance.IsPlaying))
            {
                return;
            }

            // Read attack & dash inputs
            ReadCombatInputs();
        }

        private void CheckDebugToggleHotkey()
        {
#if UNITY_EDITOR
            if (IsNetworkSessionActive) return;

            if (RoomLobbyUI.IsLobbyVisible ||
                PauseMenuUI.IsPaused ||
                HUDManager.IsAnyGameplayModalOpen ||
                SurvivorChatUI.IsTyping ||
                HUDManager.IsEndMatchVisible ||
                (GameManager.Instance != null && !GameManager.Instance.IsPlaying))
            {
                return;
            }

            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            if (kb.f7Key.wasPressedThisFrame || kb.f8Key.wasPressedThisFrame)
            {
                playerController.IsMonster = !playerController.IsMonster;
                visualView.SetShadeAppearance(playerController.IsMonster);

                if (!playerController.IsMonster)
                {
                    playerController.SpeedMultiplier = 1.0f;
                }

                string mode = playerController.IsMonster ? "<color=red>THE SHADE (PREDATOR)</color>" : "<color=green>SURVIVOR</color>";
                Debug.Log($"<color=yellow>[ShadeCombatController]</color> Player role toggled to: {mode}!");
            }
#endif
        }

        private void UpdateLightExposureSpeed()
        {
            if (IsStunned)
            {
                playerController.SpeedMultiplier = 0f;
                visualView?.SetLightExposureVisual(false, false);
                return;
            }

            Vector2 pos = transform.position;
            bool inSafeLight = SafeLightJunction.IsPositionInSafeZone(pos, out float safeDebuff);
            bool inSubstationLight = ContestedPowerSubstation.IsPositionInPoweredZone(pos, out float substationDebuff);
            bool inDroneUvFlash = DroneController.IsFlashBurstHittingPosition(pos, out float droneUvDebuff);
            bool inSceneLight = LightingController.Current != null
                ? LightingController.Current.IsLit(pos)
                : LightingController.EvaluateSceneLightSources(pos);

            isInStrongLight = inSafeLight || inSubstationLight || inDroneUvFlash;
            isExposedToLight = isInStrongLight || inSceneLight;

            if (isInStrongLight)
            {
                float strongDebuff = strongLightSlowCap;
                if (inSafeLight) strongDebuff = Mathf.Min(strongDebuff, safeDebuff);
                if (inSubstationLight) strongDebuff = Mathf.Min(strongDebuff, substationDebuff);
                if (inDroneUvFlash) strongDebuff = Mathf.Min(strongDebuff, droneUvDebuff);
                playerController.SpeedMultiplier = Mathf.Clamp(strongDebuff, 0.35f, 0.85f);
            }
            else if (isExposedToLight)
            {
                // 0.72x slowed under normal light (flashlight / station lamp / drone beam)
                playerController.SpeedMultiplier = lightSlowMult;
            }
            else
            {
                // 1.15x predator speed in darkness (3.45 vs survivor walk 3.0 / sprint 3.72)
                playerController.SpeedMultiplier = darknessSpeedMult;
            }

            visualView?.SetLightExposureVisual(isExposedToLight, isInStrongLight);
        }

        private void ReadCombatInputs()
        {
            Mouse mouse = Mouse.current;
            Keyboard kb = Keyboard.current;

            // 1. Claw Slash [Left Mouse / F Key] with 0.15s Input Buffer
            bool slashPressed = (mouse != null && mouse.leftButton.wasPressedThisFrame) ||
                                (kb != null && kb.fKey.wasPressedThisFrame);

            if (slashPressed)
            {
                slashBufferTimer = InputBufferWindow;
            }

            if (slashBufferTimer > 0f)
            {
                slashBufferTimer -= Time.deltaTime;
                if (slashTimer <= 0f && !isDashing)
                {
                    slashBufferTimer = 0f;
                    ExecuteClawSlash();
                }
            }

            // 2. Shadow Dash [Right Mouse / Space Key] with 0.15s Input Buffer
            bool dashPressed = (mouse != null && mouse.rightButton.wasPressedThisFrame) ||
                               (kb != null && kb.spaceKey.wasPressedThisFrame);

            if (dashPressed)
            {
                dashBufferTimer = InputBufferWindow;
            }

            if (dashBufferTimer > 0f)
            {
                dashBufferTimer -= Time.deltaTime;
                if (!isInStrongLight && dashTimer <= 0f && !isDashing)
                {
                    dashBufferTimer = 0f;
                    ExecuteShadowDash();
                }
            }

            // 3. Shadow Blackout Pulse [Q Key]
            if (kb != null && kb.qKey.wasPressedThisFrame && blackoutTimer <= 0f && !isDashing)
            {
                ExecuteShadowBlackout();
            }
        }

        private void ExecuteShadowBlackout()
        {
            blackoutTimer = blackoutCooldown;
            blackoutActiveRemaining = blackoutDuration;
            Vector2 origin = transform.position;

            if (IsNetworkSessionActive)
            {
                PerformShadowBlackoutServerRpc(origin);
            }
            else
            {
                ApplyShadowBlackoutLocal(origin, blackoutRadius, blackoutDuration);
            }
        }

        [ServerRpc]
        private void PerformShadowBlackoutServerRpc(Vector2 origin, ServerRpcParams rpcParams = default)
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;
            if (playerController == null || !playerController.IsMonster || IsStunned || (playerHealth != null && !playerHealth.IsAlive))
            {
                return;
            }
            if (Time.time < serverNextBlackoutTime - 0.15f)
            {
                return;
            }

            serverNextBlackoutTime = Mathf.Max(Time.time, serverNextBlackoutTime) + blackoutCooldown;
            Vector2 authOrigin = transform.position;
            LightingController.RegisterTemporaryBlackout(authOrigin, blackoutRadius, blackoutDuration);
            TriggerShadowBlackoutClientRpc(authOrigin, blackoutRadius, blackoutDuration);
        }

        [ClientRpc]
        private void TriggerShadowBlackoutClientRpc(Vector2 origin, float radius, float duration)
        {
            ApplyShadowBlackoutLocal(origin, radius, duration);
        }

        private void ApplyShadowBlackoutLocal(Vector2 origin, float radius, float duration)
        {
            LightingController.RegisterTemporaryBlackout(origin, radius, duration);

            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null ||
                TheLastSignal.Core.Bootstrap.GameBootstrap.CurrentMode == TheLastSignal.Core.Bootstrap.LaunchMode.DedicatedServer)
            {
                return;
            }

            TheLastSignal.Core.Audio.GameAudioDirector.PlayStationInteract(false);
            StartCoroutine(TemporaryDimLightsRoutine(origin, radius, duration));

            if (PlayerController.Local != null && !PlayerController.Local.IsMonster)
            {
                float dist = Vector2.Distance(origin, PlayerController.Local.transform.position);
                if (dist <= 18f)
                {
                    HUDManager.ShowToast(
                        TheLastSignal.Core.GameLocalization.Text(
                            "MẤT ĐIỆN CỤC BỘ! The Shade vừa dập đèn khu vực gần đây!",
                            "LOCAL BLACKOUT! The Shade extinguished nearby facility lights!"),
                        new Color(0.68f, 0.25f, 1.0f, 1f),
                        3.5f);
                }
            }
        }

        private static IEnumerator TemporaryDimLightsRoutine(Vector2 origin, float radius, float duration)
        {
            var affected = new System.Collections.Generic.List<UnityEngine.Rendering.Universal.Light2D>();
            float rSqr = radius * radius;
            var allLights = FindObjectsByType<UnityEngine.Rendering.Universal.Light2D>(FindObjectsInactive.Exclude);
            for (int i = 0; i < allLights.Length; i++)
            {
                var l2d = allLights[i];
                if (l2d == null || l2d.lightType == UnityEngine.Rendering.Universal.Light2D.LightType.Global) continue;
                if (((Vector2)l2d.transform.position - origin).sqrMagnitude > rSqr) continue;
                if (l2d.GetComponentInParent<PlayerController>() != null ||
                    l2d.GetComponentInParent<DroneController>() != null ||
                    l2d.GetComponentInParent<SafeLightJunction>() != null)
                {
                    continue;
                }

                string n = l2d.gameObject.name;
                if (n.IndexOf("Airlock", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    n.IndexOf("Bedroom", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                if (!dimmedLightOriginalIntensities.ContainsKey(l2d))
                {
                    dimmedLightOriginalIntensities[l2d] = l2d.intensity;
                    dimmedLightRefCounts[l2d] = 0;
                }
                dimmedLightRefCounts[l2d] = dimmedLightRefCounts[l2d] + 1;
                l2d.intensity = dimmedLightOriginalIntensities[l2d] * 0.08f;
                affected.Add(l2d);
            }

            yield return new WaitForSeconds(duration);

            for (int i = 0; i < affected.Count; i++)
            {
                var l2d = affected[i];
                if (l2d == null)
                {
                    dimmedLightOriginalIntensities.Remove(l2d);
                    dimmedLightRefCounts.Remove(l2d);
                    continue;
                }
                if (dimmedLightRefCounts.TryGetValue(l2d, out int count))
                {
                    count--;
                    if (count <= 0)
                    {
                        if (dimmedLightOriginalIntensities.TryGetValue(l2d, out float orig))
                        {
                            l2d.intensity = orig;
                        }
                        dimmedLightOriginalIntensities.Remove(l2d);
                        dimmedLightRefCounts.Remove(l2d);
                    }
                    else
                    {
                        dimmedLightRefCounts[l2d] = count;
                    }
                }
            }
        }

        private Vector2 GetAimDirection()
        {
            UnityEngine.Camera cam = UnityEngine.Camera.main;
            if (cam != null && Mouse.current != null)
            {
                Vector2 mouseScreen = Mouse.current.position.ReadValue();
                Vector3 mouseWorld = cam.ScreenToWorldPoint(new Vector3(mouseScreen.x, mouseScreen.y, -cam.transform.position.z));
                Vector2 dir = ((Vector2)mouseWorld - (Vector2)transform.position).normalized;
                if (dir.sqrMagnitude > 0.01f) return dir;
            }

            return playerController.FacingDirection.sqrMagnitude > 0.01f ? playerController.FacingDirection : Vector2.down;
        }

        // =====================================================================
        // SKILL 1: CLAW SLASH (50 DMG - 2 HITS TO DOWN)
        // =====================================================================

        private void ExecuteClawSlash()
        {
            slashTimer = slashCooldown;
            Vector2 origin = transform.position;
            Vector2 aimDir = GetAimDirection();

            // Snap facing direction toward attack target
            if (playerController != null)
            {
                playerController.SetFacingDirection(aimDir);
            }

            OnSlashPerformed?.Invoke();

            if (IsNetworkSessionActive)
            {
                PerformClawSlashServerRpc(origin, aimDir);
            }
            else
            {
                ResolveClawSlashHit(origin, aimDir);
            }
        }

        [ServerRpc]
        private void PerformClawSlashServerRpc(Vector2 origin, Vector2 aimDir)
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying) return;

            if (playerController == null || !playerController.IsMonster || IsStunned || (playerHealth != null && !playerHealth.IsAlive))
            {
                Debug.LogWarning("[ShadeCombatController] Server rejected Claw Slash: Shade is stunned, dead, or not Monster.");
                return;
            }

            if (Time.time < serverNextSlashTime - 0.15f)
            {
                Debug.LogWarning("[ShadeCombatController] Server rejected Claw Slash: ability still on cooldown.");
                return;
            }

            serverNextSlashTime = Mathf.Max(Time.time, serverNextSlashTime) + slashCooldown;
            Vector2 authoritativeOrigin = transform.position;
            if (float.IsNaN(origin.x) || float.IsNaN(origin.y) || float.IsInfinity(origin.x) || float.IsInfinity(origin.y) ||
                (origin - authoritativeOrigin).sqrMagnitude > 0.3025f ||
                IsSlashOccluded(authoritativeOrigin, origin))
            {
                origin = authoritativeOrigin;
            }

            if (float.IsNaN(aimDir.x) || float.IsNaN(aimDir.y) || float.IsInfinity(aimDir.x) || float.IsInfinity(aimDir.y) ||
                aimDir.sqrMagnitude < 0.0001f)
            {
                aimDir = playerController.FacingDirection.sqrMagnitude > 0.001f ? playerController.FacingDirection.normalized : Vector2.down;
            }
            else
            {
                aimDir.Normalize();
            }

            ResolveClawSlashHit(origin, aimDir);
        }

        private bool IsSlashOccluded(Vector2 from, Vector2 to)
        {
            if ((to - from).sqrMagnitude < 0.04f) return false;
            RaycastHit2D[] blockers = Physics2D.LinecastAll(from, to, obstacleLayer);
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

        private void SendTargetHitImpulse(PlayerController targetPc, Vector2 hitDir, float force, float staggerDuration, float slowMultiplier)
        {
            if (targetPc == null) return;
            if (IsNetworkSessionActive && targetPc.IsSpawned && !targetPc.IsOwner)
            {
                var rpcParams = new ClientRpcParams
                {
                    Send = new ClientRpcSendParams { TargetClientIds = new[] { targetPc.OwnerClientId } }
                };
                targetPc.ApplyHitImpulseClientRpc(hitDir, force, staggerDuration, slowMultiplier, rpcParams);
            }
            else
            {
                targetPc.ApplyHitImpulse(hitDir, force, staggerDuration, slowMultiplier);
            }
        }

        private void ResolveClawSlashHit(Vector2 origin, Vector2 aimDir)
        {
            Vector2 attackCenter = origin + (aimDir * (slashRange * 0.55f));
            Collider2D[] hits = Physics2D.OverlapCircleAll(attackCenter, slashRange * 0.65f);
            var hitTargets = new System.Collections.Generic.HashSet<PlayerHealth>();

            bool hitAnySurvivor = false;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider2D col = hits[i];
                if (col.gameObject == gameObject) continue;

                PlayerHealth targetHealth = col.GetComponent<PlayerHealth>();
                if (targetHealth == null) targetHealth = col.GetComponentInParent<PlayerHealth>();

                if (targetHealth != null && !targetHealth.IsDead && !targetHealth.IsEscaped && hitTargets.Add(targetHealth))
                {
                    // Ignore fellow monster
                    if (targetHealth.TryGetComponent(out PlayerController targetCtrl) && targetCtrl.IsMonster)
                    {
                        continue;
                    }

                    Vector2 targetPos = targetHealth.transform.position;
                    if (TheLastSignal.Systems.Monster.ShadeNavMeshWorld.IsPositionInAirlock(targetPos) ||
                        SafeLightJunction.IsPositionInSafeZone(targetPos, out _))
                    {
                        continue;
                    }

                    if (IsSlashOccluded(origin, targetPos))
                    {
                        continue;
                    }

                    Vector2 hitDir = ((Vector2)targetHealth.transform.position - origin).normalized;
                    if (hitDir.sqrMagnitude < 0.001f) hitDir = aimDir;

                    if (targetHealth.IsAlive)
                    {
                        targetHealth.TakeDamage(slashDamage);
                        hitAnySurvivor = true;
                        TheLastSignal.Core.GameManager.Instance?.RecordShadeSlashHit(
                            TheLastSignal.Core.GameManager.GetStatKey(playerController));
                        Debug.Log($"<color=red>[The Shade]</color> Claw Slash HIT {targetHealth.name} for {slashDamage} DMG! [HP Remaining: {targetHealth.CurrentHealth:0}/{targetHealth.MaxHealth:0}]");

                        // Apply visceral hit impulse and stagger slow to Survivor
                        if (targetHealth.TryGetComponent(out PlayerController targetPc))
                        {
                            SendTargetHitImpulse(targetPc, hitDir, force: 3.2f, staggerDuration: 0.25f, slowMultiplier: 0.35f);
                        }
                    }
                    else if (targetHealth.IsDowned)
                    {
                        // Downed players are protected from direct claw execution; only passive bleedout eliminates them.
                        hitAnySurvivor = true;

                        // Apply small jolt to downed player
                        if (targetHealth.TryGetComponent(out PlayerController targetPc))
                        {
                            SendTargetHitImpulse(targetPc, hitDir, force: 1.0f, staggerDuration: 0.1f, slowMultiplier: 0.2f);
                        }
                    }
                }
            }

            // Counter-play: The Shade can slash an airborne/deployed Recon Drone to jam it and force recall
            var hitDrones = new System.Collections.Generic.HashSet<DroneController>();
            for (int i = 0; i < hits.Length; i++)
            {
                Collider2D col = hits[i];
                if (col == null || col.gameObject == gameObject) continue;
                DroneController drone = col.GetComponent<DroneController>();
                if (drone == null) drone = col.GetComponentInParent<DroneController>();
                if (drone == null || !hitDrones.Add(drone)) continue;
                if ((!drone.IsFlightActive && drone.IsAtDockStation) || drone.IsJammed) continue;
                if (IsSlashOccluded(origin, drone.transform.position)) continue;

                drone.ApplyShadeJam();
                hitAnySurvivor = true;
            }

            // Broadcast visual and sound effect to all clients
            if (IsNetworkSessionActive)
            {
                PlaySlashFxClientRpc(attackCenter, aimDir, hitAnySurvivor);
            }
            else
            {
                if (visualView != null)
                {
                    visualView.PlaySlashEffect(attackCenter, aimDir, hitAnySurvivor);
                }
            }
        }

        [ClientRpc]
        private void PlaySlashFxClientRpc(Vector2 position, Vector2 aimDir, bool hitSurvivor)
        {
            if (visualView != null)
            {
                visualView.PlaySlashEffect(position, aimDir, hitSurvivor);
            }
        }

        // =====================================================================
        // SKILL 2: SHADOW DASH (4.5m BURST TRANSLATION - 6.0s COOLDOWN)
        // =====================================================================

        private void ExecuteShadowDash()
        {
            dashTimer = dashCooldown;
            Vector2 startPos = transform.position;
            Vector2 dashDir = GetAimDirection();

            // Snap facing direction toward dash target
            if (playerController != null)
            {
                playerController.SetFacingDirection(dashDir);
            }

            OnDashPerformed?.Invoke();

            if (IsNetworkSessionActive)
            {
                PerformShadowDashServerRpc(startPos, dashDir);
                if (IsOwner && !IsServer)
                {
                    if (activeDashCoroutine != null) StopCoroutine(activeDashCoroutine);
                    activeDashCoroutine = StartCoroutine(PerformDashCoroutine(startPos, dashDir));
                }
            }
            else
            {
                if (activeDashCoroutine != null) StopCoroutine(activeDashCoroutine);
                activeDashCoroutine = StartCoroutine(PerformDashCoroutine(startPos, dashDir));
            }
        }

        private Vector2 ComputeDashTargetPos(Vector2 startPos, Vector2 dashDir)
        {
            float castRadius = 0.35f;
            var filter = new ContactFilter2D
            {
                useTriggers = false,
                useLayerMask = true,
                layerMask = obstacleLayer
            };

            RaycastHit2D[] hits = new RaycastHit2D[12];
            int hitCount = Physics2D.CircleCast(startPos, castRadius, dashDir, filter, hits, dashDistance);

            float minDist = dashDistance;
            for (int i = 0; i < hitCount; i++)
            {
                Collider2D col = hits[i].collider;
                if (col == null || col.isTrigger || col.gameObject == gameObject) continue;
                if (col.GetComponent<PlayerController>() != null || col.GetComponentInParent<PlayerController>() != null) continue;

                if (hits[i].distance < minDist)
                {
                    minDist = hits[i].distance;
                }
            }

            float actualDist = minDist < dashDistance ? Mathf.Max(0.2f, minDist - 0.1f) : dashDistance;
            Vector2 candidateEnd = startPos + (dashDir * actualDist);
            return TheLastSignal.Systems.Monster.ShadeNavMeshWorld.ClampDashBeforeAirlock(startPos, candidateEnd, 0.30f);
        }

        [ServerRpc]
        private void PerformShadowDashServerRpc(Vector2 startPos, Vector2 dashDir)
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying)
            {
                if (!IsOwner) RejectShadowDashClientRpc(transform.position);
                return;
            }

            if (playerController == null || !playerController.IsMonster || IsStunned || (playerHealth != null && !playerHealth.IsAlive))
            {
                Debug.LogWarning("[ShadeCombatController] Server rejected Shadow Dash: Shade is stunned, dead, or not Monster.");
                if (!IsOwner) RejectShadowDashClientRpc(transform.position);
                return;
            }

            if (Time.time < serverNextDashTime - 0.15f)
            {
                Debug.LogWarning("[ShadeCombatController] Server rejected Shadow Dash: ability still on cooldown.");
                if (!IsOwner) RejectShadowDashClientRpc(transform.position);
                return;
            }

            Vector2 authoritativeStart = transform.position;
            bool serverInStrongLight = SafeLightJunction.IsPositionInSafeZone(authoritativeStart, out _)
                || ContestedPowerSubstation.IsPositionInPoweredZone(authoritativeStart, out _)
                || DroneController.IsFlashBurstHittingPosition(authoritativeStart, out _);
            if (serverInStrongLight)
            {
                Debug.LogWarning("[ShadeCombatController] Server rejected Shadow Dash: Shade is suppressed in strong light.");
                if (!IsOwner) RejectShadowDashClientRpc(authoritativeStart);
                return;
            }

            serverNextDashTime = Mathf.Max(Time.time, serverNextDashTime) + dashCooldown;
            if (float.IsNaN(startPos.x) || float.IsNaN(startPos.y) || float.IsInfinity(startPos.x) || float.IsInfinity(startPos.y) ||
                (startPos - authoritativeStart).sqrMagnitude > 2.25f)
            {
                startPos = authoritativeStart;
            }

            if (float.IsNaN(dashDir.x) || float.IsNaN(dashDir.y) || float.IsInfinity(dashDir.x) || float.IsInfinity(dashDir.y) ||
                dashDir.sqrMagnitude < 0.0001f)
            {
                dashDir = playerController.FacingDirection.sqrMagnitude > 0.001f ? playerController.FacingDirection.normalized : Vector2.down;
            }
            else
            {
                dashDir.Normalize();
            }

            Vector2 targetPos = ComputeDashTargetPos(startPos, dashDir);

            // Broadcast dash FX to all peers
            PlayDashFxClientRpc(startPos, targetPos);

            // Execute translation on Server ONLY IF Server is the Owner
            if (IsOwner)
            {
                if (activeDashCoroutine != null) StopCoroutine(activeDashCoroutine);
                activeDashCoroutine = StartCoroutine(PerformDashCoroutine(startPos, dashDir));
            }
            else
            {
                // Server doesn't fight client's NetworkTransform, but schedules authoritative landing shockwave
                if (delayedShockwaveCoroutine != null) StopCoroutine(delayedShockwaveCoroutine);
                delayedShockwaveCoroutine = StartCoroutine(DelayedShockwaveCoroutine(targetPos, dashDir));
            }
        }

        [ClientRpc]
        private void RejectShadowDashClientRpc(Vector2 authoritativePos)
        {
            if (!IsOwner || IsServer) return;
            if (activeDashCoroutine != null)
            {
                StopCoroutine(activeDashCoroutine);
                activeDashCoroutine = null;
            }
            isDashing = false;
            dashTimer = 0f;
            if (playerController != null)
            {
                playerController.IsMovementLocked = false;
            }
            transform.position = new Vector3(authoritativePos.x, authoritativePos.y, transform.position.z);
            if (TryGetComponent(out Rigidbody2D rb2d))
            {
                rb2d.position = authoritativePos;
                rb2d.linearVelocity = Vector2.zero;
            }
        }

        private IEnumerator DelayedShockwaveCoroutine(Vector2 targetPos, Vector2 dashDir)
        {
            yield return new WaitForSeconds(dashDuration);
            delayedShockwaveCoroutine = null;
            if (IsStunned || (playerHealth != null && !playerHealth.IsAlive)) yield break;
            ApplyDashLandingShockwave(targetPos, dashDir);
        }

        private void ApplyDashLandingShockwave(Vector2 landingPos, Vector2 dashDir)
        {
            Collider2D[] colliders = Physics2D.OverlapCircleAll(landingPos, 0.95f);
            var hitTargets = new System.Collections.Generic.HashSet<PlayerHealth>();
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider2D col = colliders[i];
                if (col.gameObject == gameObject) continue;

                PlayerHealth targetHealth = col.GetComponent<PlayerHealth>();
                if (targetHealth == null) targetHealth = col.GetComponentInParent<PlayerHealth>();
                if (targetHealth != null && !targetHealth.IsDead && !targetHealth.IsEscaped && hitTargets.Add(targetHealth))
                {
                    if (targetHealth.TryGetComponent(out PlayerController targetCtrl) && targetCtrl.IsMonster)
                    {
                        continue;
                    }

                    Vector2 targetPos = targetHealth.transform.position;
                    if (TheLastSignal.Systems.Monster.ShadeNavMeshWorld.IsPositionInAirlock(targetPos) ||
                        SafeLightJunction.IsPositionInSafeZone(targetPos, out _) ||
                        IsSlashOccluded(landingPos, targetPos))
                    {
                        continue;
                    }

                    Vector2 pushDir = (targetPos - landingPos).normalized;
                    if (pushDir.sqrMagnitude < 0.001f) pushDir = dashDir;

                    if (targetHealth.TryGetComponent(out PlayerController targetPc))
                    {
                        SendTargetHitImpulse(targetPc, pushDir, force: 2.8f, staggerDuration: 0.35f, slowMultiplier: 0.40f);
                        Debug.Log($"<color=red>[The Shade]</color> Shadow Dash Landing Shockwave pushed & staggered Survivor {targetHealth.name}!");
                    }
                }
            }
        }

        [ClientRpc]
        private void PlayDashFxClientRpc(Vector2 startPos, Vector2 endPos)
        {
            if (visualView != null)
            {
                visualView.PlayDashEffect(startPos, endPos, dashDuration);
            }
        }

        private IEnumerator PerformDashCoroutine(Vector2 startPos, Vector2 dashDir)
        {
            isDashing = true;

            // Lock WASD movement during dash so physics velocity doesn't fight dash translation
            if (playerController != null)
            {
                playerController.IsMovementLocked = true;
                playerController.SetFacingDirection(dashDir);
            }

            // Trigger-safe CircleCast sweep check so triggers & players never block the dash
            Vector2 targetPos = ComputeDashTargetPos(startPos, dashDir);

            if (!IsNetworkSessionActive && visualView != null)
            {
                visualView.PlayDashEffect(startPos, targetPos, dashDuration);
            }

            Rigidbody2D rb = GetComponent<Rigidbody2D>();
            float elapsed = 0f;
            var waitFixed = new WaitForFixedUpdate();

            while (elapsed < dashDuration)
            {
                yield return waitFixed;
                elapsed += Time.fixedDeltaTime;
                float t = Mathf.Clamp01(elapsed / dashDuration);
                // Ease-out quadratic curve for snappy start and smooth deceleration
                float curve = 1f - (1f - t) * (1f - t);
                Vector2 newPos = Vector2.Lerp(startPos, targetPos, curve);

                if (rb != null)
                {
                    rb.MovePosition(newPos);
                }
                else
                {
                    transform.position = newPos;
                }
            }

            if (rb != null)
            {
                rb.MovePosition(targetPos);
                rb.linearVelocity = Vector2.zero;
            }
            else
            {
                transform.position = targetPos;
            }

            // Apply arrival shockwave on local machine when offline or host
            if (!IsNetworkSessionActive || IsServer)
            {
                ApplyDashLandingShockwave(targetPos, dashDir);
            }

            // Unlock WASD movement upon dash completion
            if (playerController != null)
            {
                playerController.IsMovementLocked = false;
            }

            isDashing = false;
        }

        // =====================================================================
        // TARGET PERCEPTION (FOR HUD RETICLE FEEDBACK)
        // =====================================================================

        private void UpdateTargetDetection()
        {
            nearestSurvivor = null;
            float nearestDistSqr = slashRange * slashRange;
            Vector2 myPos = transform.position;

            var activePlayers = PlayerHealth.ActivePlayers;
            for (int i = 0; i < activePlayers.Count; i++)
            {
                PlayerHealth pHealth = activePlayers[i];
                if (pHealth == null || pHealth.IsDead || pHealth.IsEscaped || pHealth.gameObject == gameObject) continue;

                if (pHealth.TryGetComponent(out PlayerController targetCtrl) && targetCtrl.IsMonster)
                {
                    continue; // Skip fellow monster
                }

                float distSqr = ((Vector2)pHealth.transform.position - myPos).sqrMagnitude;
                if (distSqr <= nearestDistSqr)
                {
                    nearestDistSqr = distSqr;
                    nearestSurvivor = pHealth;
                }
            }
        }
    }
}
