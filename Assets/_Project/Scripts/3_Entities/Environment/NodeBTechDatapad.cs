using UnityEngine;
using TheLastSignal.Core.Interaction;
using TheLastSignal.Entities.Player;
using TheLastSignal.UI;

namespace TheLastSignal.Entities.Environment
{
    /// <summary>
    /// Interactive dropped technician datapad with glowing cracked screen.
    /// Environmental storytelling lore carrier dropped in blood trail.
    /// </summary>
    [RequireComponent(typeof(Collider2D))]
    public class NodeBTechDatapad : InteractableBase
    {
        [Header("Datapad Lore")]
        [TextArea(2, 4)]
        [SerializeField] private string transmission = "GHI CHÚ CHƯA GỬI: '...Nó không phải là hỏng hóc kỹ thuật thông thường. Nó đang săn chúng tôi. Tôi đã ngắt mạch trạm Junction để làm chậm bước chân của nó... Chúa phù hộ chúng ta.'";

        private void Awake()
        {
            promptMessage = "[E] Kiểm Tra Datapad Rơi";
        }

        public override string GetInteractionPrompt()
        {
            return TheLastSignal.Core.GameLocalization.Text(promptMessage,
                promptMessage.Contains("Đã Đọc") ? "[E] Dropped Datapad (Read)" : "[E] Inspect Dropped Datapad");
        }

        protected override void ProcessInteraction(PlayerController player)
        {
            HUDManager.ShowToast(
                "Datapad: 'Tôi đã ngắt mạch Node B để làm chậm nó...'",
                new Color(1.0f, 0.45f, 0.40f, 1f),
                4.2f);
            Debug.Log($"<color=red>[Datapad Kỹ Thuật Viên]</color> {player.name} kiểm tra màn hình vỡ:\n\"{transmission}\"");
            promptMessage = "[E] Datapad Rơi (Đã Đọc)";
        }

        public void ResetDatapad()
        {
            promptMessage = "[E] Kiểm Tra Datapad Rơi";
        }

        protected override void OnInteractionFailed(PlayerController player)
        {
            Debug.LogWarning($"[NodeBTechDatapad] {player.name} không thể với tới datapad.");
        }
    }
}
