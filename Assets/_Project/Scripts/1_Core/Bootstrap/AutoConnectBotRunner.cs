using System.Collections;
using System.Text;
using Unity.Netcode;
using UnityEngine;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Core.Bootstrap
{
    /// <summary>
    /// Runs only when launched with CLI "-autoConnectHost" + "-joinToken" flags.
    /// Connects directly to a Dedicated Server over real UDP (NetworkManagerExt.ConnectDirect),
    /// logs full NGO spawn/role/player state, and optionally drives the spawned PlayerController
    /// as a test bot ("-autoMoveBot true") to verify real 4-player UDP replication.
    /// </summary>
    public class AutoConnectBotRunner : MonoBehaviour
    {
        private bool connectionAttempted;
        private bool spawnedLogged;
        private float startTime;
        private float nextTelemetryTime;
        private float nextActionStepTime;
        private int actionStep;

        private void Start()
        {
            if (!GameBootstrap.Config.HasAutoConnect)
            {
                Destroy(this);
                return;
            }

            StartCoroutine(ConnectRoutine());
        }

        private IEnumerator ConnectRoutine()
        {
            yield return new WaitForSecondsRealtime(0.6f);
            if (connectionAttempted) yield break;
            connectionAttempted = true;

            LaunchModeConfig cfg = GameBootstrap.Config;
            NetworkManagerExt nmExt = FindAnyObjectByType<NetworkManagerExt>();
            if (nmExt == null)
            {
                Debug.LogError("[AutoBot] NetworkManagerExt not found; aborting auto-connect.");
                yield break;
            }

            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientDisconnectCallback += HandleDisconnected;
            }

            Debug.Log($"[AutoBot] Connecting directly via UDP to {cfg.AutoConnectHost}:{cfg.AutoConnectPort} (AutoMoveBot={cfg.AutoMoveBot})...");
            byte[] tokenBytes = Encoding.UTF8.GetBytes(cfg.JoinToken);
            bool ok = nmExt.ConnectDirect(cfg.AutoConnectHost, cfg.AutoConnectPort, tokenBytes);
            if (!ok)
            {
                Debug.LogError("[AutoBot] ConnectDirect returned false.");
            }
            startTime = Time.realtimeSinceStartup;
        }

        private void HandleDisconnected(ulong clientId)
        {
            if (NetworkManager.Singleton != null && clientId == NetworkManager.Singleton.LocalClientId)
            {
                string reason = NetworkManager.Singleton.DisconnectReason;
                Debug.LogWarning($"[AutoBot] Local client {clientId} disconnected. Reason=\"{reason}\"");
            }
        }

        private void Update()
        {
            PlayerController local = PlayerController.Local;
            if (local == null || !local.IsSpawned || !local.IsOwner)
            {
                return;
            }

            if (!spawnedLogged)
            {
                spawnedLogged = true;
                startTime = Time.realtimeSinceStartup;
                nextTelemetryTime = Time.realtimeSinceStartup + 1.0f;
                nextActionStepTime = Time.realtimeSinceStartup + 2.0f;

                local.SetControlEnabled(true);
                string roleName = local.IsMonster
                    ? "TheShade"
                    : (local.TryGetComponent(out PlayerRole pr) ? pr.Role.ToString() : "Survivor");

                Debug.Log($"[AutoBot] SPAWNED_LOCAL ClientId={local.OwnerClientId} Slot={local.SlotIndex} IsMonster={local.IsMonster} Role={roleName} Pos={local.transform.position} TotalPlayersSeen={PlayerHealth.ActivePlayers.Count}");
            }

            if (!GameBootstrap.Config.AutoMoveBot)
            {
                return;
            }

            float elapsed = Time.realtimeSinceStartup - startTime;
            float phaseOffset = (local.SlotIndex + 1) * 1.35f;
            Vector2 moveDir = new Vector2(
                Mathf.Cos(elapsed * 1.15f + phaseOffset),
                Mathf.Sin(elapsed * 0.95f + phaseOffset)).normalized;
            bool sprint = ((int)(elapsed / 3.0f) % 2 == 0);
            local.SetBotMovement(moveDir, sprint);

            if (Time.realtimeSinceStartup >= nextActionStepTime)
            {
                nextActionStepTime = Time.realtimeSinceStartup + 3.0f;
                actionStep++;

                if (!local.IsMonster && local.TryGetComponent(out PlayerFlashlight pf) && actionStep <= 3)
                {
                    pf.RequestToggle();
                }
            }

            if (Time.realtimeSinceStartup >= nextTelemetryTime)
            {
                nextTelemetryTime = Time.realtimeSinceStartup + 2.0f;
                string roleName = local.IsMonster
                    ? "TheShade"
                    : (local.TryGetComponent(out PlayerRole pr) ? pr.Role.ToString() : "Survivor");

                float hp = local.TryGetComponent(out PlayerHealth ph) ? ph.CurrentHealth : -1f;
                float stam = local.TryGetComponent(out PlayerStamina ps) ? ps.CurrentStamina : -1f;
                float san = local.TryGetComponent(out PlayerSanityState psan) ? psan.Sanity : -1f;
                bool flashOn = local.TryGetComponent(out PlayerFlashlight pf) && pf.IsOn;

                Debug.Log($"[AutoBot] TICK t={elapsed:0.0}s ClientId={local.OwnerClientId} Role={roleName} Pos=({local.transform.position.x:0.00},{local.transform.position.y:0.00}) HP={hp:0} Stam={stam:0.0} San={san:0.0} Flash={flashOn} PlayersActive={PlayerHealth.ActivePlayers.Count}");
            }
        }

        private void OnDestroy()
        {
            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientDisconnectCallback -= HandleDisconnected;
            }
            if (PlayerController.Local != null)
            {
                PlayerController.Local.ClearBotMovement();
            }
        }
    }
}
