using System;
using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;
using TheLastSignal.Core;
using TheLastSignal.Core.Audio;
using TheLastSignal.Core.Bootstrap;
using TheLastSignal.Entities.Drone;
using TheLastSignal.Entities.Environment;
using TheLastSignal.Entities.Monster;
using TheLastSignal.Systems.Lighting;
using TheLastSignal.UI;

namespace TheLastSignal.Entities.Player
{
    /// <summary>
    /// Logistics' EMP Shockwave stun ability against The Shade (F-07, F-11, DS-02a, DS-03b).
    /// Server-validated: role check (only Logistics may trigger), alive guard (Downed/Dead blocked),
    /// cooldown, range, and line of sight against obstacle/wall layers.
    /// On success, calls ShadeStunState.ServerApplyStun on The Shade and broadcasts EMP Shockwave VFX + SFX.
    /// </summary>
    [RequireComponent(typeof(PlayerRole))]
    [RequireComponent(typeof(PlayerController))]
    public class LogisticsStunAbility : NetworkBehaviour
    {
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        [SerializeField] private LightingConfigSO lightingConfig;

        private readonly NetworkVariable<float> cooldownRemaining = new NetworkVariable<float>(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private PlayerRole playerRole;
        private PlayerController playerController;
        private PlayerHealth playerHealth;
        private float offlineCooldownRemaining;
        private int cachedWallLayerMask;
        private int cachedInteractableMask;
        private ContactFilter2D cachedCombinedFilter;
        private readonly RaycastHit2D[] linecastBuffer = new RaycastHit2D[8];
        private float serverCooldownLocal;
        private float cooldownNetSyncTimer;
        private static Sprite cachedRingSprite;
        private static Material cachedArcMaterial;

        public float CooldownRemaining => IsNetworkSessionActive && IsSpawned
            ? Mathf.Max(0f, cooldownRemaining.Value)
            : Mathf.Max(0f, offlineCooldownRemaining);

        public float MaxCooldown => playerRole != null && playerRole.Data != null ? playerRole.Data.stunCooldown : 15f;
        public float StunDuration => playerRole != null && playerRole.Data != null ? playerRole.Data.stunDuration : 3f;
        public float StunRange => playerRole != null && playerRole.Data != null ? playerRole.Data.stunRange : 4f;
        public bool IsReady => CooldownRemaining <= 0f;

        /// <summary>Raised locally with human-readable status feedback (success hit or rejection reason).</summary>
        public event Action<string, bool> OnAbilityFeedback;

        public void ResetCooldown()
        {
            offlineCooldownRemaining = 0f;
            if (IsNetworkSessionActive && IsServer && IsSpawned)
            {
                cooldownRemaining.Value = 0f;
            }
        }

        private void Awake()
        {
            playerRole = GetComponent<PlayerRole>();
            playerController = GetComponent<PlayerController>();
            playerHealth = GetComponent<PlayerHealth>();

            cachedWallLayerMask = lightingConfig != null ? lightingConfig.WallLayer.value : 0;
            if (cachedWallLayerMask == 0)
            {
                cachedWallLayerMask = LayerMask.GetMask("Obstacle", "Wall", "Walls");
            }
            cachedInteractableMask = LayerMask.GetMask("Interactable");
            cachedCombinedFilter = new ContactFilter2D
            {
                useTriggers = false,
                useLayerMask = true,
                layerMask = cachedWallLayerMask | cachedInteractableMask
            };
        }

        private void Update()
        {
            bool isLocalOwner = (IsNetworkSessionActive && IsSpawned) ? IsOwner : !IsNetworkSessionActive;

            // Server-side cooldown countdown (also drives the offline fallback countdown directly).
            if ((IsNetworkSessionActive && IsServer) || !IsNetworkSessionActive)
            {
                TickCooldown(Time.deltaTime);
            }

            if (!isLocalOwner ||
                playerController == null ||
                playerRole == null ||
                RoomLobbyUI.IsLobbyVisible ||
                PauseMenuUI.IsPaused ||
                HUDManager.IsEndMatchVisible ||
                HUDManager.IsAnyGameplayModalOpen ||
                SurvivorChatUI.IsTyping ||
                DroneController.IsLocalOperatorFlying ||
                (GameManager.Instance != null && !GameManager.Instance.IsPlaying) ||
                !playerController.ControlEnabled ||
                playerController.IsMovementLocked ||
                playerController.IsMonster ||
                !RoleAbilityValidator.CanUseLogisticsAbility(playerRole.Role, allowSoloAllRoles: true))
            {
                return;
            }

            if (playerController != null && playerController.IsMonster) return;
            if (TryGetComponent(out PlayerHealth health) && !health.IsAlive) return;

            Keyboard keyboard = Keyboard.current;
            if (keyboard != null && keyboard.qKey.wasPressedThisFrame)
            {
                RequestUseAbility();
            }
        }

        private void TickCooldown(float deltaTime)
        {
            if (IsNetworkSessionActive)
            {
                if (cooldownRemaining.Value > 0f || serverCooldownLocal > 0f)
                {
                    if (serverCooldownLocal <= 0f || cooldownRemaining.Value > serverCooldownLocal)
                    {
                        serverCooldownLocal = cooldownRemaining.Value;
                    }
                    serverCooldownLocal = Mathf.Max(0f, serverCooldownLocal - deltaTime);
                    cooldownNetSyncTimer += deltaTime;
                    if (serverCooldownLocal <= 0f || cooldownNetSyncTimer >= 0.1f)
                    {
                        cooldownNetSyncTimer = 0f;
                        cooldownRemaining.Value = serverCooldownLocal;
                    }
                }
            }
            else if (offlineCooldownRemaining > 0f)
            {
                offlineCooldownRemaining = Mathf.Max(0f, offlineCooldownRemaining - deltaTime);
            }
        }

        public void RequestUseAbility()
        {
            if (IsNetworkSessionActive)
            {
                RequestUseAbilityRpc();
            }
            else
            {
                TryUseAbility(playerRole, playerController);
            }
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestUseAbilityRpc(RpcParams rpcParams = default)
        {
            TryUseAbility(playerRole, playerController);
        }

        /// <summary>
        /// Checks whether an active Shade target is currently within range and unobstructed line of sight.
        /// Pure read-only query for local UI indicators.
        /// </summary>
        public bool HasShadeInRangeAndSight(out float distance)
        {
            distance = float.MaxValue;
            if (playerController == null) return false;

            Component target = FindShadeTarget(playerController);
            if (target == null) return false;

            Vector2 selfPos = playerController.transform.position;
            Vector2 targetPos = target.transform.position;
            distance = Vector2.Distance(selfPos, targetPos);

            return distance <= StunRange && !IsOccludedByWall(selfPos, targetPos);
        }

        /// <summary>
        /// Server-authoritative (and offline-fallback) validation + application.
        /// </summary>
        private void TryUseAbility(PlayerRole role, PlayerController controller)
        {
            if (GameManager.Instance != null && !GameManager.Instance.IsPlaying)
            {
                return;
            }

            if (role == null || controller == null)
            {
                return;
            }

            if (!RoleAbilityValidator.CanUseLogisticsAbility(role.Role, allowSoloAllRoles: true) || controller.IsMonster)
            {
                Debug.LogWarning($"[LogisticsStunAbility] Rejected: {controller.name} is not Logistics.");
                SendFeedbackToOwner("emp_wrong_role", false);
                return;
            }

            if (playerHealth != null && !playerHealth.IsAlive)
            {
                Debug.LogWarning($"[LogisticsStunAbility] Rejected: {controller.name} is Downed/Dead.");
                SendFeedbackToOwner("emp_incapacitated", false);
                return;
            }

            if (!IsReady)
            {
                Debug.LogWarning($"[LogisticsStunAbility] Rejected: ability still on cooldown ({CooldownRemaining:0.0}s).");
                SendFeedbackToOwner(string.Format(System.Globalization.CultureInfo.InvariantCulture, "emp_cooldown:{0:0.0}", CooldownRemaining), false);
                return;
            }

            Component target = FindShadeTarget(controller);
            if (target == null)
            {
                Debug.LogWarning("[LogisticsStunAbility] Rejected: no living Shade target found.");
                SendFeedbackToOwner("emp_no_target", false);
                return;
            }

            RoleData data = role.Data;
            Vector2 selfPosition = controller.transform.position;
            Vector2 targetPosition = target.transform.position;
            float range = data != null ? data.stunRange : 4f;
            float duration = data != null ? data.stunDuration : 3f;
            float cooldown = data != null ? data.stunCooldown : 15f;

            float distSqr = (targetPosition - selfPosition).sqrMagnitude;
            if (distSqr > range * range)
            {
                float dist = Mathf.Sqrt(distSqr);
                Debug.LogWarning($"[LogisticsStunAbility] Rejected: Shade out of range ({dist:0.1}m > {range:0.1}m).");
                SendFeedbackToOwner(string.Format(System.Globalization.CultureInfo.InvariantCulture, "emp_out_of_range:{0:0.1}/{1:0.0}", dist, range), false);
                return;
            }

            if (IsOccludedByWall(selfPosition, targetPosition))
            {
                Debug.LogWarning("[LogisticsStunAbility] Rejected: no line of sight to the Shade.");
                SendFeedbackToOwner("emp_occluded", false);
                return;
            }

            if (target.TryGetComponent(out ShadeStunState stunState))
            {
                stunState.ServerApplyStun(duration);
                TheLastSignal.Core.GameManager.Instance?.RecordUtilityControlAssist(
                    TheLastSignal.Core.GameManager.GetStatKey(controller));
            }

            if (IsNetworkSessionActive)
            {
                cooldownRemaining.Value = cooldown;
                PlayEmpShockwaveClientRpc(selfPosition, targetPosition, range);
            }
            else
            {
                offlineCooldownRemaining = cooldown;
                PlayEmpShockwaveLocalFx(selfPosition, targetPosition, range);
            }

            SendFeedbackToOwner(string.Format(System.Globalization.CultureInfo.InvariantCulture, "emp_hit:{0:0.0}", duration), true);
            Debug.Log($"<color=cyan>[LogisticsStunAbility]</color> {controller.name} stunned The Shade ({target.name}) for {duration:0.1}s.");
        }

        private void SendFeedbackToOwner(string message, bool success)
        {
            if (IsNetworkSessionActive && IsSpawned)
            {
                var rpcParams = new ClientRpcParams
                {
                    Send = new ClientRpcSendParams { TargetClientIds = new[] { OwnerClientId } }
                };
                NotifyAbilityFeedbackClientRpc(message, success, rpcParams);
            }
            else
            {
                OnAbilityFeedback?.Invoke(message, success);
            }
        }

        [ClientRpc]
        private void NotifyAbilityFeedbackClientRpc(string message, bool success, ClientRpcParams rpcParams = default)
        {
            if (!IsOwner) return;
            OnAbilityFeedback?.Invoke(message, success);
        }

        [ClientRpc]
        private void PlayEmpShockwaveClientRpc(Vector2 origin, Vector2 targetPos, float range)
        {
            PlayEmpShockwaveLocalFx(origin, targetPos, range);
        }

        private void PlayEmpShockwaveLocalFx(Vector2 origin, Vector2 targetPos, float range)
        {
            if (GameBootstrap.CurrentMode == LaunchMode.DedicatedServer)
            {
                return;
            }

            // Audio discharge at EMP pulse origin (z = 0 planar 3D spatialization)
            AudioClip empClip = ShadeAudioSynthesizer.GetEmpStunClip();
            if (empClip != null)
            {
                ProceduralAudioUtility.PlayWorldOneShot(empClip, origin, 0.72f, 1f, 3.0f, 22.0f);
            }

            // Subtle tactile screen shake
            TheLastSignal.Entities.Camera.CameraFollow.Shake(0.10f, 0.14f);

            // Spawn expanding EMP shockwave ring and arc beam
            StartCoroutine(EmpShockwaveRoutine(origin, targetPos, range));
        }

        private IEnumerator EmpShockwaveRoutine(Vector2 origin, Vector2 targetPos, float range)
        {
            if (cachedRingSprite == null)
            {
                cachedRingSprite = CreateEmpRingSprite();
            }

            // 1. Expanding EMP Shockwave Ring from Logistic player
            GameObject ringGo = new GameObject("FX_Logistics_EMP_Ring");
            ringGo.transform.position = new Vector3(origin.x, origin.y, 0f);
            SpriteRenderer ringSr = ringGo.AddComponent<SpriteRenderer>();
            ringSr.sprite = cachedRingSprite;
            ringSr.sortingLayerName = "Characters";
            ringSr.sortingOrder = 18;
            ringSr.color = new Color(0.05f, 0.88f, 1.0f, 0.90f);

            // 2. Electric EMP Arc Line from Logistic to The Shade
            GameObject arcGo = new GameObject("FX_Logistics_EMP_Arc");
            LineRenderer arcLr = arcGo.AddComponent<LineRenderer>();
            arcLr.sortingLayerName = "Characters";
            arcLr.sortingOrder = 19;
            arcLr.startWidth = 0.10f;
            arcLr.endWidth = 0.06f;
            if (cachedArcMaterial == null)
            {
                Shader defaultShader = Shader.Find("Sprites/Default");
                if (defaultShader != null)
                {
                    cachedArcMaterial = new Material(defaultShader);
                }
            }
            if (cachedArcMaterial != null)
            {
                arcLr.sharedMaterial = cachedArcMaterial;
            }
            arcLr.startColor = new Color(0.4f, 0.95f, 1.0f, 0.95f);
            arcLr.endColor = new Color(0.95f, 0.7f, 0.15f, 0.95f);

            int arcPoints = 10;
            arcLr.positionCount = arcPoints;

            // Target diameter ~ range * 2 (sprite is 64px at 32 PPU = 2 world units base diameter)
            float targetScale = Mathf.Max(1.0f, range);
            float duration = 0.38f;
            float elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float ease = 1f - (1f - t) * (1f - t);

                if (ringGo != null)
                {
                    float s = Mathf.Lerp(0.35f, targetScale, ease);
                    ringGo.transform.localScale = new Vector3(s, s, 1f);
                    ringSr.color = new Color(0.05f, 0.88f, 1.0f, Mathf.Lerp(0.90f, 0f, t));
                }

                if (arcGo != null && arcLr != null)
                {
                    float arcAlpha = Mathf.Lerp(1f, 0f, Mathf.Clamp01(t * 1.35f));
                    arcLr.startColor = new Color(0.4f, 0.95f, 1.0f, arcAlpha);
                    arcLr.endColor = new Color(1.0f, 0.85f, 0.3f, arcAlpha);

                    Vector2 dir = (targetPos - origin);
                    Vector2 perp = dir.sqrMagnitude > 0.001f
                        ? new Vector2(-dir.y, dir.x).normalized
                        : Vector2.up;

                    for (int i = 0; i < arcPoints; i++)
                    {
                        float frac = (float)i / (arcPoints - 1);
                        Vector2 p = Vector2.Lerp(origin, targetPos, frac);
                        if (i > 0 && i < arcPoints - 1)
                        {
                            p += perp * UnityEngine.Random.Range(-0.22f, 0.22f);
                        }
                        arcLr.SetPosition(i, new Vector3(p.x, p.y, -0.05f));
                    }
                }

                yield return null;
            }

            if (ringGo != null) Destroy(ringGo);
            if (arcGo != null) Destroy(arcGo);
        }

        private static Sprite CreateEmpRingSprite()
        {
            const int size = 128;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            Color clear = new Color(0, 0, 0, 0);
            Vector2 center = new Vector2(size * 0.5f, size * 0.5f);
            float outerR = size * 0.48f;
            float innerR = size * 0.39f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dist = Vector2.Distance(new Vector2(x, y), center);
                    if (dist >= innerR && dist <= outerR)
                    {
                        float mid = (innerR + outerR) * 0.5f;
                        float norm = 1f - Mathf.Abs(dist - mid) / ((outerR - innerR) * 0.5f);
                        tex.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(norm * 1.2f)));
                    }
                    else if (dist < innerR && dist > innerR * 0.72f)
                    {
                        float fade = (dist - innerR * 0.72f) / (innerR * 0.28f);
                        tex.SetPixel(x, y, new Color(0.5f, 0.95f, 1f, fade * 0.25f));
                    }
                    else
                    {
                        tex.SetPixel(x, y, clear);
                    }
                }
            }

            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 64f);
        }

        private static Component FindShadeTarget(PlayerController requester)
        {
            Vector2 requesterPos = requester.transform.position;
            PlayerController closest = null;
            float closestDistSqr = float.MaxValue;

            var activePlayers = PlayerHealth.ActivePlayers;
            for (int i = 0; i < activePlayers.Count; i++)
            {
                PlayerHealth health = activePlayers[i];
                if (health == null || health.IsDead)
                {
                    continue;
                }

                if (health.TryGetComponent(out PlayerController candidate) && candidate != requester && candidate.IsMonster)
                {
                    float dSqr = ((Vector2)candidate.transform.position - requesterPos).sqrMagnitude;
                    if (dSqr < closestDistSqr)
                    {
                        closestDistSqr = dSqr;
                        closest = candidate;
                    }
                }
            }

            if (closest != null)
            {
                return closest;
            }

            var aiShades = TheLastSignal.Entities.Monster.ShadeAIController.ActiveInstances;
            for (int i = 0; i < aiShades.Count; i++)
            {
                var ai = aiShades[i];
                if (ai != null && ai.isActiveAndEnabled)
                {
                    return ai;
                }
            }
            return null;
        }

        private bool IsOccludedByWall(Vector2 from, Vector2 to)
        {
            if (cachedCombinedFilter.layerMask.value == 0)
            {
                return false;
            }

            int hitCount = Physics2D.Linecast(from, to, cachedCombinedFilter, linecastBuffer);
            for (int i = 0; i < hitCount; i++)
            {
                Collider2D col = linecastBuffer[i].collider;
                if (col == null || col.isTrigger) continue;

                if (cachedWallLayerMask != 0 && ((cachedWallLayerMask & (1 << col.gameObject.layer)) != 0))
                {
                    return true;
                }

                DoorController door = col.GetComponentInParent<DoorController>();
                if (door != null && !door.IsOpen) return true;

                Door legacyDoor = col.GetComponentInParent<Door>();
                if (legacyDoor != null && !legacyDoor.IsOpen) return true;
            }

            return false;
        }
    }
}
