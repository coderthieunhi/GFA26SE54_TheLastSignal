using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using TheLastSignal.Core;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Entities
{
    /// <summary>
    /// Emergency Exit extraction zone (F-08, DS-02b).
    /// Locked during gameplay until required machines are repaired (or Reactor Core activates Evacuation).
    /// Strictly rejects The Shade (Monsters) and Downed/Dead/Escaped Survivors from extracting.
    /// Supports per-survivor extraction (Dead by Daylight style) so multiple Survivors can escape through any open exit.
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class ExitZone : MonoBehaviour
    {
        [Header("Visual Feedback")]
        [SerializeField] private SpriteRenderer zoneRenderer;
        [SerializeField] private Color lockedColor = new Color(0.85f, 0.20f, 0.20f, 0.40f);
        [SerializeField] private Color unlockedColor = new Color(0.20f, 1.0f, 0.45f, 0.85f);

        private readonly Dictionary<int, float> lastRequestTimeByPlayer = new Dictionary<int, float>();
        private bool isUnlocked = false;

        public bool IsTriggered => lastRequestTimeByPlayer.Count > 0;
        public bool IsUnlocked => isUnlocked;

        private void Awake()
        {
            if (zoneRenderer == null)
            {
                zoneRenderer = GetComponent<SpriteRenderer>();
            }
            ApplyUnlockedVisual(false);
        }

        private void Reset()
        {
            Collider2D col = GetComponent<Collider2D>();
            if (col != null)
            {
                col.isTrigger = true;
            }
        }

        public void ResetTrigger()
        {
            lastRequestTimeByPlayer.Clear();
            SetUnlocked(false);
        }

        public void SetUnlocked(bool unlocked)
        {
            isUnlocked = unlocked;
            ApplyUnlockedVisual(unlocked);
        }

        public bool IsPointInsideOrNear(Vector2 worldPos, float tolerance = 1.5f)
        {
            Collider2D col = GetComponent<Collider2D>();
            if (col != null)
            {
                Vector2 closest = col.ClosestPoint(worldPos);
                return (closest - worldPos).sqrMagnitude <= (tolerance * tolerance);
            }
            return ((Vector2)transform.position - worldPos).sqrMagnitude <= (tolerance * tolerance + 9.0f);
        }

        private void ApplyUnlockedVisual(bool unlocked)
        {
            if (zoneRenderer != null)
            {
                zoneRenderer.color = unlocked ? unlockedColor : lockedColor;
            }
        }

        private void OnTriggerEnter2D(Collider2D other)
        {
            TryTriggerExit(other);
        }

        private void OnTriggerStay2D(Collider2D other)
        {
            TryTriggerExit(other);
        }

        private void TryTriggerExit(Collider2D other)
        {
            bool unlocked = isUnlocked || (GameManager.Instance != null && GameManager.Instance.AreEmergencyExitsUnlocked);
            if (!unlocked)
            {
                return;
            }

            if (GameManager.Instance == null || !GameManager.Instance.IsEvacuating)
            {
                return;
            }

            PlayerController player = other.GetComponent<PlayerController>();
            if (player == null) player = other.GetComponentInParent<PlayerController>();
            if (player == null || player.IsMonster)
            {
                return;
            }

            // DS-02b: Only living Survivors who have not already Escaped can extract
            if (player.TryGetComponent(out PlayerHealth health) && !health.IsAlive)
            {
                return;
            }

            int key = player.SlotIndex >= 0 ? player.SlotIndex : 0;
            if (lastRequestTimeByPlayer.TryGetValue(key, out float lastTime) && Time.time - lastTime < 0.75f)
            {
                return;
            }

            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            {
                if (!player.IsOwner && !NetworkManager.Singleton.IsServer)
                {
                    return;
                }

                lastRequestTimeByPlayer[key] = Time.time;

                if (NetworkManager.Singleton.IsServer)
                {
                    Debug.Log($"[ExitZone] Living Survivor '{player.name}' reached unlocked Emergency Exit; marking Escaped.");
                    GameManager.Instance?.NotifySurvivorEscaped(player);
                }
                else if (player.IsOwner && NetworkGameState.Instance != null)
                {
                    NetworkGameState.Instance.RequestExitExtractionRpc(transform.position);
                }
            }
            else
            {
                lastRequestTimeByPlayer[key] = Time.time;
                Debug.Log($"[ExitZone] Survivor '{player.name}' reached Emergency Exit; marking Escaped.");
                GameManager.Instance?.NotifySurvivorEscaped(player);
            }
        }

        private void OnDrawGizmos()
        {
            Gizmos.color = isUnlocked ? new Color(0.2f, 1f, 0.4f, 0.35f) : new Color(1f, 0.25f, 0.25f, 0.25f);
            Collider2D col = GetComponent<Collider2D>();
            if (col != null)
            {
                Gizmos.matrix = col.transform.localToWorldMatrix;
                if (col is BoxCollider2D box)
                {
                    Gizmos.DrawCube(box.offset, box.size);
                }
                else
                {
                    Gizmos.DrawCube(Vector3.zero, Vector3.one);
                }
            }
        }
    }
}
