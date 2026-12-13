using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Core
{
    /// <summary>
    /// Places 1–4 players onto <see cref="PlayerSpawnPoint"/> slots at session start / restart.
    /// Prototype defaults to 1 player; extra points stay in the scene for co-op later.
    /// </summary>
    public class PlayerSpawner : MonoBehaviour
    {
        public const int MaxPlayers = PlayerSpawnPoint.MaxSlots;

        [SerializeField, Range(1, MaxPlayers)] private int playersToSpawn = 1;
        [SerializeField] private PlayerController playerPrefab;
        [SerializeField] private LayerMask blockedLayers;
        [SerializeField] private float spawnClearRadius = 0.4f;

        private readonly List<PlayerController> spawnedPlayers = new List<PlayerController>(MaxPlayers);
        private readonly Dictionary<int, PlayerSpawnPoint> pointsBySlot = new Dictionary<int, PlayerSpawnPoint>(MaxPlayers);

        public IReadOnlyList<PlayerController> SpawnedPlayers => spawnedPlayers;

        public int PlayersToSpawn => playersToSpawn;

        /// <summary>
        /// Story 3.1: when an NGO session is running, NetworkManager owns player lifetime (it spawns
        /// one Player per connected client) and each owner places itself. This spawner must then not
        /// Instantiate anything, or every peer would get a second, non-networked ghost player.
        /// </summary>
        private static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        private void Awake()
        {
            // Fulfill criterion: "Player does not appear before game initialization is complete"
            // Hide any pre-existing scene players immediately until SpawnPlayers is called.
            PlayerController[] existing = FindObjectsByType<PlayerController>(FindObjectsInactive.Include);
            for (int i = 0; i < existing.Length; i++)
            {
                if (existing[i] != null)
                {
                    existing[i].gameObject.SetActive(false);
                }
            }
        }

        public void CollectSpawnPoints()
        {
            pointsBySlot.Clear();
            PlayerSpawnPoint[] points = FindObjectsByType<PlayerSpawnPoint>();
            for (int i = 0; i < points.Length; i++)
            {
                PlayerSpawnPoint point = points[i];
                if (!pointsBySlot.ContainsKey(point.SlotIndex))
                {
                    pointsBySlot.Add(point.SlotIndex, point);
                }
            }
        }

        /// <summary>
        /// Spawns or teleports players onto slots 0..N-1. Existing scene players are reused before
        /// instantiating the prefab so the prototype can keep the authored Player object.
        /// </summary>
        public void SpawnPlayers()
        {
            CollectSpawnPoints();
            spawnedPlayers.Clear();

            if (IsNetworkSessionActive)
            {
                AdoptNetworkedPlayers();
                return;
            }

            List<PlayerController> existing = new List<PlayerController>(
                FindObjectsByType<PlayerController>(FindObjectsInactive.Include));

            int count = Mathf.Clamp(playersToSpawn, 1, MaxPlayers);
            for (int slot = 0; slot < count; slot++)
            {
                Vector2 position = ResolveSpawnPosition(slot);
                PlayerController player = AcquirePlayer(existing, slot);
                player.gameObject.SetActive(true);
                player.BindSlot(slot);
                player.ResetState(position);
                spawnedPlayers.Add(player);
            }

            for (int i = 0; i < existing.Count; i++)
            {
                PlayerController leftover = existing[i];
                if (leftover != null && !spawnedPlayers.Contains(leftover))
                {
                    leftover.gameObject.SetActive(false);
                }
            }
        }

        /// <summary>
        /// Tracks the NGO-spawned players so the session flow has a roster to work with. NetworkManager
        /// created these, so nothing is instantiated or destroyed here.
        /// </summary>
        private void AdoptNetworkedPlayers()
        {
            CollectSpawnPoints();
            PlayerController[] players = FindObjectsByType<PlayerController>(FindObjectsInactive.Include);
            for (int i = 0; i < players.Length; i++)
            {
                PlayerController pc = players[i];
                if (pc == null) continue;
                if (pc.IsSpawned)
                {
                    pc.gameObject.SetActive(true);
                    spawnedPlayers.Add(pc);

                    if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer)
                    {
                        if (pc.TryGetComponent(out PlayerHealth health))
                        {
                            health.ResetHealth();
                        }
                        if (pc.TryGetComponent(out PlayerSanityState sanity))
                        {
                            sanity.ResetSanity();
                        }
                        if (pc.TryGetComponent(out ShadeStunState stun))
                        {
                            stun.ServerClearStun();
                        }
                        if (pc.TryGetComponent(out PlayerFlashlight fl))
                        {
                            fl.ServerForceSetEnabled(!pc.IsMonster);
                        }
                        if (pc.TryGetComponent(out PlayerStamina stamina))
                        {
                            stamina.ResetForNewMatch();
                        }
                        if (pc.TryGetComponent(out LogisticsStunAbility stunAbility))
                        {
                            stunAbility.ResetCooldown();
                        }
                        Vector2 spawnPos = ResolveSpawnPosition(pc.SlotIndex);
                        pc.ResetForNewMatchClientRpc(spawnPos);
                    }
                }
                else
                {
                    // Disable stale offline scene Player so it never duplicates the local networked avatar
                    pc.gameObject.SetActive(false);
                }
            }
        }

        public void DisableUnspawnedOfflinePlayers()
        {
            PlayerController[] players = FindObjectsByType<PlayerController>(FindObjectsInactive.Include);
            for (int i = 0; i < players.Length; i++)
            {
                PlayerController pc = players[i];
                if (pc != null && !pc.IsSpawned)
                {
                    pc.gameObject.SetActive(false);
                }
            }
        }

        public Vector2 ResolvePlayerSpawnPosition(int slot) => ResolveSpawnPosition(slot);

        public void ResetSpawnedPlayers()
        {
            CollectSpawnPoints();
            for (int i = 0; i < spawnedPlayers.Count; i++)
            {
                PlayerController player = spawnedPlayers[i];
                if (player == null)
                {
                    continue;
                }

                // Owner-authoritative transforms: only the owner may reposition its own body.
                if (IsNetworkSessionActive && !player.IsOwner)
                {
                    continue;
                }

                player.ResetState(ResolveSpawnPosition(player.SlotIndex));
            }
        }

        public void SetControlEnabled(bool enabled)
        {
            for (int i = 0; i < spawnedPlayers.Count; i++)
            {
                if (spawnedPlayers[i] == null)
                {
                    continue;
                }

                // `controlEnabled` is a local input gate, so the Host must not toggle it on bodies
                // owned by remote clients — each owner manages its own.
                if (IsNetworkSessionActive && !spawnedPlayers[i].IsOwner)
                {
                    continue;
                }

                spawnedPlayers[i].SetControlEnabled(enabled);
            }
        }

        private PlayerController AcquirePlayer(List<PlayerController> existing, int slot)
        {
            for (int i = 0; i < existing.Count; i++)
            {
                PlayerController candidate = existing[i];
                if (candidate == null)
                {
                    continue;
                }

                existing.RemoveAt(i);
                return candidate;
            }

            if (playerPrefab == null)
            {
                Debug.LogError("[PlayerSpawner] No unused PlayerController in the scene and no prefab assigned.");
                GameObject fallback = new GameObject($"Player_P{slot + 1}");
                fallback.AddComponent<Rigidbody2D>();
                fallback.AddComponent<CapsuleCollider2D>();
                return fallback.AddComponent<PlayerController>();
            }

            return Instantiate(playerPrefab);
        }

        private Vector2 ResolveSpawnPosition(int slot)
        {
            Vector2 desired = pointsBySlot.TryGetValue(slot, out PlayerSpawnPoint point)
                ? point.Position
                : Vector2.zero;

            return FindClearPosition(desired);
        }

        private Vector2 FindClearPosition(Vector2 desired)
        {
            if (!IsBlocked(desired))
            {
                return desired;
            }

            Vector2[] offsets =
            {
                Vector2.up, Vector2.down, Vector2.left, Vector2.right,
                new Vector2(1f, 1f), new Vector2(-1f, 1f),
                new Vector2(1f, -1f), new Vector2(-1f, -1f)
            };

            for (int radius = 1; radius <= 3; radius++)
            {
                for (int i = 0; i < offsets.Length; i++)
                {
                    Vector2 candidate = desired + offsets[i] * radius;
                    if (!IsBlocked(candidate))
                    {
                        Debug.LogWarning($"[PlayerSpawner] Spawn {desired} was blocked; using {candidate}.");
                        return candidate;
                    }
                }
            }

            Debug.LogWarning($"[PlayerSpawner] Could not find a clear spawn near {desired}; using it anyway.");
            return desired;
        }

        private bool IsBlocked(Vector2 position)
        {
            LayerMask mask = blockedLayers != 0 ? blockedLayers : LayerMask.GetMask("Obstacle");
            if (mask == 0)
            {
                return false;
            }

            Collider2D hit = Physics2D.OverlapCircle(position, spawnClearRadius, mask);
            return hit != null;
        }
    }
}
