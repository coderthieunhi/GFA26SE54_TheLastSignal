using System;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.Events;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Core.Interaction
{
    /// <summary>
    /// NetworkBehaviour counterpart of <see cref="InteractableBase"/> for shared world interactables
    /// synchronized via Netcode for GameObjects.
    /// </summary>
    public abstract class NetworkInteractableBase : NetworkBehaviour, IInteractable
    {
        protected static bool IsNetworkSessionActive =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

        [Header("Interaction Settings")]
        [SerializeField] protected string promptMessage = "[E] Interact";
        [SerializeField] protected bool isAvailable = true;

        [Header("Events")]
        public UnityEvent<PlayerController> onInteractionSuccess;
        public UnityEvent<PlayerController> onInteractionFailed;

        public event Action<PlayerController> OnInteractionSuccessEvent;
        public event Action<PlayerController> OnInteractionFailedEvent;

        public bool IsAvailable
        {
            get => isAvailable;
            set => isAvailable = value;
        }

        public virtual string InteractionPrompt => GetInteractionPrompt();

        public virtual string GetInteractionPrompt()
        {
            if (string.IsNullOrEmpty(promptMessage) || promptMessage == "[E] Tương tác" || promptMessage == "[E] Interact")
            {
                return GameLocalization.Text("[E] Tương tác", "[E] Interact");
            }

            return promptMessage;
        }

        public virtual bool CanInteract(PlayerController player)
        {
            if (!isAvailable || player == null) return false;

            if (!IsWithinInteractionRange(player, player.InteractionRange))
            {
                return false;
            }

            return CheckCustomConditions(player);
        }

        protected bool IsWithinInteractionRange(PlayerController player, float maxRange)
        {
            if (player == null) return false;

            Collider2D col = GetComponent<Collider2D>();
            float sqrDistance;
            if (col != null)
            {
                Vector2 closest = col.ClosestPoint(player.transform.position);
                sqrDistance = (closest - (Vector2)player.transform.position).sqrMagnitude;
            }
            else
            {
                sqrDistance = (transform.position - player.transform.position).sqrMagnitude;
            }

            return sqrDistance <= (maxRange * maxRange);
        }

        protected static bool TryGetPlayerByClientId(ulong clientId, out PlayerController player)
        {
            player = null;
            if (NetworkManager.Singleton == null) return false;
            if (!NetworkManager.Singleton.ConnectedClients.TryGetValue(clientId, out NetworkClient client)) return false;
            if (client.PlayerObject == null) return false;
            return client.PlayerObject.TryGetComponent(out player) && player != null;
        }

        protected virtual bool CheckCustomConditions(PlayerController player) => true;

        public void Interact(PlayerController player)
        {
            if (CanInteract(player))
            {
                ProcessInteraction(player);
                onInteractionSuccess?.Invoke(player);
                OnInteractionSuccessEvent?.Invoke(player);
            }
            else
            {
                OnInteractionFailed(player);
                onInteractionFailed?.Invoke(player);
                OnInteractionFailedEvent?.Invoke(player);
            }
        }

        protected abstract void ProcessInteraction(PlayerController player);

        protected virtual void OnInteractionFailed(PlayerController player) { }
    }
}
