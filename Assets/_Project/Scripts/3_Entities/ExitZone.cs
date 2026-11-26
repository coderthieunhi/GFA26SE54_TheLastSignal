using Unity.Netcode;
using UnityEngine;
using TheLastSignal.Core;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Entities
{
    /// <summary>
    /// Emergency Exit extraction zone (F-08, DS-02b).
    /// Locked during gameplay until required machines are repaired (or Reactor Core activates Evacuation).
    /// Strictly rejects The Shade (Monsters) and Downed/Dead Survivors from extracting.
    /// When networked, routes extraction requests through NetworkGameState for Host validation.
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class ExitZone : MonoBehaviour
    {
        [Header("Visual Feedback")]
        [SerializeField] private SpriteRenderer zoneRenderer;
        [SerializeField] private Color lockedColor = new Color(0.85f, 0.20f, 0.20f, 0.40f);
        [SerializeField] private Color unlockedColor = new Color(0.20f, 1.0f, 0.45f, 0.85f);

        private bool isTriggered = false;
        private bool isUnlocked = false;

        public bool IsTriggered => isTriggered;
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
            isTriggered = false;
            SetUnlocked(false);
        }

        public void SetUnlocked(bool unlocked)
        {
            isUnlocked = unlocked;
            ApplyUnlockedVisual(unlocked);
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
            if (isTriggered) return;

            bool unlocked = isUnlocked || (GameManager.Instance != null && GameManager.Instance.AreEmergencyExitsUnlocked);
            if (!unlocked)
            {
                return;
            }

            PlayerController player = other.GetComponent<PlayerController>() ?? other.GetComponentInParent<PlayerController>();
            if (player == null || player.IsMonster)
            {
                return;
            }

            // DS-02b: Downed or Dead Survivors cannot trigger exit extraction
            if (player.TryGetComponent(out PlayerHealth health) && !health.IsAlive)
            {
                return;
            }

            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
            {
                if (!player.IsOwner && !NetworkManager.Singleton.IsServer)
                {
                    return;
                }

                if (NetworkManager.Singleton.IsServer)
                {
                    isTriggered = true;
                    Debug.Log($"[ExitZone] Living Survivor '{player.name}' reached unlocked Emergency Exit; notifying Host.");
                    GameManager.Instance?.NotifyExitReached();
                }
                else if (player.IsOwner && NetworkGameState.Instance != null)
                {
                    isTriggered = true;
                    NetworkGameState.Instance.RequestExitExtractionRpc(transform.position);
                }
            }
            else
            {
                isTriggered = true;
                Debug.Log($"[ExitZone] Survivor '{player.name}' reached Emergency Exit; notifying win condition.");
                GameManager.Instance?.NotifyExitReached();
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
