using UnityEngine;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Player;

namespace TheLastSignal.Entities.Environment
{
    /// <summary>
    /// Secondary interactable relay (e.g. Master Console) that forwards activation requests
    /// directly to the primary <see cref="ReactorCoreConsole"/> on the central core prop.
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class ReactorCoreInteractionProxy : InteractableBase
    {
        [SerializeField] private ReactorCoreConsole targetReactor;

        public ReactorCoreConsole TargetReactor => targetReactor;

        private void Awake()
        {
            if (targetReactor == null)
            {
                targetReactor = FindAnyObjectByType<ReactorCoreConsole>();
            }
            promptMessage = "[E] Activate Reactor Core";
        }

        public override string GetInteractionPrompt()
        {
            return targetReactor != null
                ? targetReactor.GetInteractionPrompt()
                : TheLastSignal.Core.GameLocalization.Text(
                    "[E] Gạt Cần Kích Hoạt Lò Phản Ứng",
                    "[E] Activate Reactor Core");
        }

        protected override bool CheckCustomConditions(PlayerController player)
        {
            if (player == null || player.IsMonster) return false;
            if (player.TryGetComponent(out PlayerHealth ph) && !ph.IsAlive) return false;
            return targetReactor != null && targetReactor.CanActivateState();
        }

        protected override void ProcessInteraction(PlayerController player)
        {
            if (targetReactor != null)
            {
                targetReactor.ActivateFromProxy(player);
            }
        }
    }
}
